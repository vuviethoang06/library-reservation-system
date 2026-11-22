namespace Library.Shared.Models;

/// <summary>Trạng thái xử lý của yêu cầu đặt mượn.</summary>
public enum ReservationStatus
{
    Pending,   // vừa gửi, đang nằm trong RabbitMQ chờ Worker
    Reserved,  // Worker xác nhận còn bản và đã giữ sách
    Rejected,  // Worker từ chối (hết bản, trùng yêu cầu, ...)
    Borrowed,  // người dùng đã nhận sách
    Returned   // người dùng đã trả sách
}

/// <summary>Trạng thái của từng bản sách vật lý.</summary>
public enum CopyStatus
{
    Available,
    Reserved,
    Borrowed
}

public class Book
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Isbn { get; set; } = "";
    public string? Description { get; set; }
    public List<BookCopy> Copies { get; set; } = new();
}

public class BookCopy
{
    public int Id { get; set; }
    public int BookId { get; set; }
    public Book? Book { get; set; }
    public string Barcode { get; set; } = "";
    public CopyStatus Status { get; set; } = CopyStatus.Available;

    /// <summary>Concurrency token: chống 2 tiến trình cùng giữ một bản sách.</summary>
    public int Version { get; set; }
}

public class User
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string Email { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class Reservation
{
    public Guid Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int BookId { get; set; }
    public Book? Book { get; set; }
    public int? BookCopyId { get; set; }
    public ReservationStatus Status { get; set; } = ReservationStatus.Pending;
    public string? Note { get; set; }
    public string CorrelationId { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
