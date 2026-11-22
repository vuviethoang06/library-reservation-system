using Library.Shared.Models;

namespace Library.Api;

public record LoginRequest(string Email, string Password);

public record CreateReservationRequest(int UserId, int BookId);

public record BookSummaryDto(int Id, string Title, string Author, string Isbn, int TotalCopies, int AvailableCopies);

public record CopyDto(int Id, string Barcode, CopyStatus Status);

public record BookDetailDto(int Id, string Title, string Author, string Isbn, string? Description,
    int TotalCopies, int AvailableCopies, List<CopyDto> Copies);

public record AvailabilityDto(int BookId, string Title, int TotalCopies, int Available, int Reserved, int Borrowed);

public record UserDto(int Id, string FullName, string Email);

public record ReservationDto(Guid Id, int UserId, int BookId, string BookTitle, ReservationStatus Status,
    string? Note, int? BookCopyId, DateTime CreatedAt, DateTime UpdatedAt);
