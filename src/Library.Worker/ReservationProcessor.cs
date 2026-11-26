using Library.Shared.Data;
using Library.Shared.Messaging;
using Library.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace Library.Worker;

/// <summary>Nghiệp vụ xử lý một yêu cầu đặt mượn: kiểm tra số bản khả dụng, xác nhận hoặc từ chối.</summary>
public class ReservationProcessor(LibraryDbContext db, IConfiguration config, ILogger<ReservationProcessor> log)
{
    public async Task ProcessAsync(ReservationRequestedMessage msg, CancellationToken ct)
    {
        var reservation = await db.Reservations.FirstOrDefaultAsync(r => r.Id == msg.ReservationId, ct);
        if (reservation is null)
        {
            log.LogWarning("Không tìm thấy yêu cầu {ReservationId} trong DB, bỏ qua", msg.ReservationId);
            return;
        }

        // Idempotent consumer: message có thể bị giao lại, chỉ xử lý khi còn Pending
        if (reservation.Status != ReservationStatus.Pending)
        {
            log.LogInformation("Yêu cầu {ReservationId} đã xử lý (trạng thái {Status}), bỏ qua message trùng",
                reservation.Id, reservation.Status);
            return;
        }

        // Mô phỏng thời gian xử lý để thấy rõ tính bất đồng bộ (Pending -> Reserved/Rejected)
        var delay = config.GetValue("Worker:SimulatedDelayMs", 0);
        if (delay > 0) await Task.Delay(delay, ct);

        var alreadyHolding = await db.Reservations.AnyAsync(r =>
            r.Id != reservation.Id && r.UserId == reservation.UserId && r.BookId == reservation.BookId &&
            (r.Status == ReservationStatus.Reserved || r.Status == ReservationStatus.Borrowed), ct);

        if (alreadyHolding)
        {
            Reject(reservation, "Người dùng đang giữ hoặc đang mượn cuốn sách này");
        }
        else
        {
            var copy = await db.BookCopies
                .Where(c => c.BookId == reservation.BookId && c.Status == CopyStatus.Available)
                .OrderBy(c => c.Id)
                .FirstOrDefaultAsync(ct);

            if (copy is null)
            {
                Reject(reservation, "Hết bản khả dụng");
            }
            else
            {
                copy.Status = CopyStatus.Reserved;
                copy.Version++; // concurrency token: nếu ai đó vừa đổi bản này, SaveChanges sẽ ném lỗi và được thử lại
                reservation.BookCopyId = copy.Id;
                reservation.Status = ReservationStatus.Reserved;
                reservation.Note = $"Đã giữ bản {copy.Barcode}";
                log.LogInformation("Xác nhận yêu cầu {ReservationId}: giữ bản {Barcode}", reservation.Id, copy.Barcode);
            }
        }

        reservation.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct); // một transaction duy nhất cho cả bản sách và yêu cầu
    }

    /// <summary>Dùng khi xử lý thất bại hoàn toàn (message đi vào dead-letter queue).</summary>
    public async Task MarkFailedAsync(Guid reservationId, string reason, CancellationToken ct)
    {
        var r = await db.Reservations.FirstOrDefaultAsync(x => x.Id == reservationId, ct);
        if (r is null || r.Status != ReservationStatus.Pending) return;
        Reject(r, reason);
        r.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
    }

    private void Reject(Reservation r, string reason)
    {
        r.Status = ReservationStatus.Rejected;
        r.Note = reason;
        log.LogInformation("Từ chối yêu cầu {ReservationId}: {Reason}", r.Id, reason);
    }
}
