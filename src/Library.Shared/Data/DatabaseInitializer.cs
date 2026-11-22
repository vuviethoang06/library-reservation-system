using Library.Shared.Models;
using Library.Shared.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Library.Shared.Data;

public static class DatabaseInitializer
{
    /// <summary>API gọi: tạo schema + dữ liệu mẫu (có retry khi DB chưa sẵn sàng).</summary>
    public static async Task InitializeAsync(IServiceProvider sp, CancellationToken ct)
    {
        using var scope = sp.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
        var log = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.EnsureCreatedAsync(ct);
                // Nâng cấp CSDL cũ (chưa có cột mật khẩu) mà không mất dữ liệu
                await db.Database.ExecuteSqlRawAsync(
                    "ALTER TABLE \"Users\" ADD COLUMN IF NOT EXISTS \"PasswordHash\" character varying(300) NOT NULL DEFAULT ''", ct);
                if (!await db.Books.AnyAsync(ct)) await SeedAsync(db, ct);

                var noPassword = await db.Users.Where(u => u.PasswordHash == "").ToListAsync(ct);
                foreach (var u in noPassword) u.PasswordHash = PasswordHasher.Hash(PasswordHasher.DefaultPassword);
                if (noPassword.Count > 0) await db.SaveChangesAsync(ct);
                log.LogInformation("Database sẵn sàng.");
                return;
            }
            catch (Exception ex) when (attempt < 30 && !ct.IsCancellationRequested)
            {
                log.LogWarning(ex, "Database chưa sẵn sàng (lần {Attempt}), thử lại sau 2s", attempt);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    /// <summary>Worker gọi: chỉ chờ cho tới khi schema của API đã được tạo.</summary>
    public static async Task WaitUntilReadyAsync(IServiceProvider sp, CancellationToken ct)
    {
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");
        for (var attempt = 1; !ct.IsCancellationRequested; attempt++)
        {
            try
            {
                using var scope = sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<LibraryDbContext>();
                await db.Books.AnyAsync(ct); // lỗi nếu bảng chưa tồn tại
                log.LogInformation("Worker: database sẵn sàng.");
                return;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("Worker: chờ database/schema (lần {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }

    private static async Task SeedAsync(LibraryDbContext db, CancellationToken ct)
    {
        var books = new (string Title, string Author, string Isbn, string Desc, int Copies)[]
        {
            ("Clean Code", "Robert C. Martin", "9780132350884", "Nghệ thuật viết mã sạch.", 3),
            ("Design Patterns", "Gang of Four", "9780201633610", "23 mẫu thiết kế hướng đối tượng kinh điển.", 2),
            ("Designing Data-Intensive Applications", "Martin Kleppmann", "9781449373320", "Nền tảng hệ thống dữ liệu phân tán.", 2),
            ("Building Microservices", "Sam Newman", "9781492034025", "Thiết kế hệ thống microservices.", 1),
            ("Enterprise Integration Patterns", "Gregor Hohpe", "9780321200686", "Các mẫu tích hợp và messaging.", 2),
            ("C# in Depth", "Jon Skeet", "9781617294532", "Đi sâu vào ngôn ngữ C#.", 1),
            ("Lập trình hướng đối tượng với C#", "Nhiều tác giả", "9786041000001", "Giáo trình lập trình hướng đối tượng.", 4),
            ("Hệ phân tán: nguyên lý và mô hình", "Nhiều tác giả", "9786041000002", "Giáo trình phát triển ứng dụng phân tán.", 2),
        };

        var n = 0;
        foreach (var (title, author, isbn, desc, copies) in books)
        {
            var book = new Book { Title = title, Author = author, Isbn = isbn, Description = desc };
            for (var i = 1; i <= copies; i++)
                book.Copies.Add(new BookCopy { Barcode = $"BK{++n:D4}", Status = CopyStatus.Available });
            db.Books.Add(book);
        }

        string Pw() => PasswordHasher.Hash(PasswordHasher.DefaultPassword);
        db.Users.AddRange(
            new User { FullName = "Nguyễn Văn An", Email = "an.nguyen@example.com", PasswordHash = Pw() },
            new User { FullName = "Trần Thị Bình", Email = "binh.tran@example.com", PasswordHash = Pw() },
            new User { FullName = "Lê Minh Cường", Email = "cuong.le@example.com", PasswordHash = Pw() },
            new User { FullName = "Phạm Thu Dung", Email = "dung.pham@example.com", PasswordHash = Pw() });

        await db.SaveChangesAsync(ct);
    }
}
