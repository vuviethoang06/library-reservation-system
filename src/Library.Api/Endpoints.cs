using System.Security.Claims;
using Library.Shared.Data;
using Library.Shared.Messaging;
using Library.Shared.Models;
using Library.Shared.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;

namespace Library.Api;

public static class Endpoints
{
    private static int Uid(ClaimsPrincipal p) => int.Parse(p.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static IResult Forbidden() =>
        Results.Json(new { error = "Bạn không có quyền truy cập dữ liệu của người dùng khác" }, statusCode: 403);

    public static void MapLibraryEndpoints(this WebApplication app)
    {
        // Health check: kiểm tra kết nối DB
        app.MapGet("/health", async (LibraryDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct)
                ? Results.Ok(new { status = "Healthy" })
                : Results.Json(new { status = "Unhealthy" }, statusCode: 503));

        // ---------- Xác thực ----------
        app.MapPost("/auth/login", async (LoginRequest req, HttpContext http, LibraryDbContext db,
            ILoggerFactory lf, CancellationToken ct) =>
        {
            var email = (req.Email ?? "").Trim().ToLower();
            var user = await db.Users.FirstOrDefaultAsync(x => x.Email.ToLower() == email, ct);
            if (user is null || string.IsNullOrEmpty(req.Password) ||
                !PasswordHasher.Verify(req.Password, user.PasswordHash))
            {
                lf.CreateLogger("Auth").LogWarning("Đăng nhập thất bại cho email {Email}", email);
                return Results.Json(new { error = "Sai email hoặc mật khẩu" }, statusCode: 401);
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.Id.ToString()),
                new(ClaimTypes.Name, user.FullName),
                new(ClaimTypes.Email, user.Email)
            };
            var principal = new ClaimsPrincipal(
                new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal);

            lf.CreateLogger("Auth").LogInformation("Người dùng {UserId} đăng nhập", user.Id);
            return Results.Ok(new UserDto(user.Id, user.FullName, user.Email));
        });

        app.MapPost("/auth/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok(new { message = "Đã đăng xuất" });
        });

        app.MapGet("/auth/me", async (ClaimsPrincipal me, LibraryDbContext db, CancellationToken ct) =>
        {
            var user = await db.Users.AsNoTracking().Where(u => u.Id == Uid(me))
                .Select(u => new UserDto(u.Id, u.FullName, u.Email)).FirstOrDefaultAsync(ct);
            return user is null ? Results.Json(new { error = "Chưa đăng nhập" }, statusCode: 401) : Results.Ok(user);
        }).RequireAuthorization();

        // ---------- Sách (tra cứu công khai) ----------
        // 1. Danh sách sách (tùy chọn ?search=)
        app.MapGet("/books", async (string? search, LibraryDbContext db, CancellationToken ct) =>
        {
            var q = db.Books.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLower();
                q = q.Where(b => b.Title.ToLower().Contains(s) || b.Author.ToLower().Contains(s));
            }

            var items = await q.OrderBy(b => b.Title)
                .Select(b => new BookSummaryDto(b.Id, b.Title, b.Author, b.Isbn,
                    b.Copies.Count, b.Copies.Count(c => c.Status == CopyStatus.Available)))
                .ToListAsync(ct);
            return Results.Ok(items);
        });

        // 1. Chi tiết sách
        app.MapGet("/books/{id:int}", async (int id, LibraryDbContext db, CancellationToken ct) =>
        {
            var book = await db.Books.AsNoTracking().Where(b => b.Id == id)
                .Select(b => new BookDetailDto(b.Id, b.Title, b.Author, b.Isbn, b.Description,
                    b.Copies.Count, b.Copies.Count(c => c.Status == CopyStatus.Available),
                    b.Copies.OrderBy(c => c.Id).Select(c => new CopyDto(c.Id, c.Barcode, c.Status)).ToList()))
                .FirstOrDefaultAsync(ct);
            return book is null ? Results.NotFound(new { error = $"Không tìm thấy sách {id}" }) : Results.Ok(book);
        });

        // 2. Số bản đang khả dụng
        app.MapGet("/books/{id:int}/availability", async (int id, LibraryDbContext db, CancellationToken ct) =>
        {
            var info = await db.Books.AsNoTracking().Where(b => b.Id == id)
                .Select(b => new AvailabilityDto(b.Id, b.Title, b.Copies.Count,
                    b.Copies.Count(c => c.Status == CopyStatus.Available),
                    b.Copies.Count(c => c.Status == CopyStatus.Reserved),
                    b.Copies.Count(c => c.Status == CopyStatus.Borrowed)))
                .FirstOrDefaultAsync(ct);
            return info is null ? Results.NotFound(new { error = $"Không tìm thấy sách {id}" }) : Results.Ok(info);
        });

        // ---------- Người dùng (cần đăng nhập) ----------
        app.MapGet("/users", async (LibraryDbContext db, CancellationToken ct) =>
            Results.Ok(await db.Users.AsNoTracking().OrderBy(u => u.Id)
                .Select(u => new UserDto(u.Id, u.FullName, u.Email)).ToListAsync(ct)))
            .RequireAuthorization();

        // 8. Danh sách sách đang mượn / đã đặt của chính người dùng đang đăng nhập
        app.MapGet("/users/{userId:int}/reservations",
            async (int userId, ReservationStatus? status, ClaimsPrincipal me, LibraryDbContext db, CancellationToken ct) =>
            {
                if (userId != Uid(me)) return Forbidden();

                var q = db.Reservations.AsNoTracking().Where(r => r.UserId == userId);
                if (status is not null) q = q.Where(r => r.Status == status);

                var items = await q.OrderByDescending(r => r.CreatedAt).Select(ToDto).ToListAsync(ct);
                return Results.Ok(items);
            }).RequireAuthorization();

        // ---------- Yêu cầu đặt mượn (cần đăng nhập) ----------
        // 3 + 4. Gửi yêu cầu -> lưu Pending -> đẩy vào RabbitMQ -> trả 202 Accepted
        app.MapPost("/reservations", async (CreateReservationRequest req, ClaimsPrincipal me, HttpContext http,
            LibraryDbContext db, ReservationPublisher publisher, ILogger<ReservationPublisher> log, CancellationToken ct) =>
        {
            if (req.UserId <= 0 || req.BookId <= 0)
                return Results.BadRequest(new { error = "userId và bookId phải là số dương" });
            if (req.UserId != Uid(me)) return Forbidden();
            if (!await db.Books.AnyAsync(b => b.Id == req.BookId, ct))
                return Results.NotFound(new { error = $"Không tìm thấy sách {req.BookId}" });

            var correlationId = (string?)http.Items["CorrelationId"] ?? Guid.NewGuid().ToString("N");
            var now = DateTime.UtcNow;
            var reservation = new Reservation
            {
                Id = Guid.NewGuid(),
                UserId = req.UserId,
                BookId = req.BookId,
                Status = ReservationStatus.Pending,
                Note = "Đang chờ xử lý",
                CorrelationId = correlationId,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Reservations.Add(reservation);
            await db.SaveChangesAsync(ct);
            log.LogInformation("Tạo yêu cầu {ReservationId} (user {UserId}, book {BookId}) trạng thái Pending",
                reservation.Id, req.UserId, req.BookId);

            try
            {
                await publisher.PublishAsync(new ReservationRequestedMessage(
                    reservation.Id, req.UserId, req.BookId, correlationId, now), ct);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Không đẩy được yêu cầu {ReservationId} vào RabbitMQ", reservation.Id);
                reservation.Status = ReservationStatus.Rejected;
                reservation.Note = "Hệ thống hàng đợi tạm thời không khả dụng, vui lòng thử lại sau";
                reservation.UpdatedAt = DateTime.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
                return Results.Json(new { error = reservation.Note, reservationId = reservation.Id }, statusCode: 503);
            }

            return Results.Accepted($"/reservations/{reservation.Id}", new
            {
                reservationId = reservation.Id,
                status = reservation.Status,
                correlationId,
                statusUrl = $"/reservations/{reservation.Id}"
            });
        }).RequireAuthorization();

        // 7. Tra cứu trạng thái yêu cầu (chỉ yêu cầu của chính mình)
        app.MapGet("/reservations/{id:guid}", async (Guid id, ClaimsPrincipal me, LibraryDbContext db, CancellationToken ct) =>
        {
            var r = await db.Reservations.AsNoTracking().Where(x => x.Id == id).Select(ToDto).FirstOrDefaultAsync(ct);
            if (r is null) return Results.NotFound(new { error = $"Không tìm thấy yêu cầu {id}" });
            return r.UserId != Uid(me) ? Forbidden() : Results.Ok(r);
        }).RequireAuthorization();

        // Nhận sách: Reserved -> Borrowed
        app.MapPost("/reservations/{id:guid}/borrow", (Guid id, ClaimsPrincipal me, LibraryDbContext db, CancellationToken ct) =>
            TransitionAsync(db, id, Uid(me), ReservationStatus.Reserved, ReservationStatus.Borrowed,
                CopyStatus.Borrowed, "Người dùng đã nhận sách", ct)).RequireAuthorization();

        // Trả sách: Borrowed -> Returned (bản sách khả dụng trở lại)
        app.MapPost("/reservations/{id:guid}/return", (Guid id, ClaimsPrincipal me, LibraryDbContext db, CancellationToken ct) =>
            TransitionAsync(db, id, Uid(me), ReservationStatus.Borrowed, ReservationStatus.Returned,
                CopyStatus.Available, "Người dùng đã trả sách", ct)).RequireAuthorization();
    }

    private static readonly System.Linq.Expressions.Expression<Func<Reservation, ReservationDto>> ToDto =
        r => new ReservationDto(r.Id, r.UserId, r.BookId, r.Book!.Title, r.Status, r.Note,
            r.BookCopyId, r.CreatedAt, r.UpdatedAt);

    private static async Task<IResult> TransitionAsync(LibraryDbContext db, Guid id, int userId,
        ReservationStatus expected, ReservationStatus next, CopyStatus copyNext, string note, CancellationToken ct)
    {
        var r = await db.Reservations.Include(x => x.Book).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) return Results.NotFound(new { error = $"Không tìm thấy yêu cầu {id}" });
        if (r.UserId != userId) return Forbidden();
        if (r.Status != expected)
            return Results.Conflict(new { error = $"Yêu cầu đang ở trạng thái {r.Status}, cần {expected}" });

        var copy = await db.BookCopies.FirstOrDefaultAsync(c => c.Id == r.BookCopyId, ct);
        if (copy is null) return Results.Conflict(new { error = "Yêu cầu chưa gắn với bản sách nào" });

        copy.Status = copyNext;
        copy.Version++;
        r.Status = next;
        r.Note = note;
        r.UpdatedAt = DateTime.UtcNow;

        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "Dữ liệu vừa bị thay đổi, vui lòng thử lại" });
        }

        return Results.Ok(new ReservationDto(r.Id, r.UserId, r.BookId, r.Book!.Title, r.Status, r.Note,
            r.BookCopyId, r.CreatedAt, r.UpdatedAt));
    }
}
