using System.Net.Http.Json;
using System.Text.Json;

namespace Library.Client;

public record BookSummary(int Id, string Title, string Author, string Isbn, int TotalCopies, int AvailableCopies);
public record CopyInfo(int Id, string Barcode, string Status);
public record BookDetail(int Id, string Title, string Author, string Isbn, string? Description,
    int TotalCopies, int AvailableCopies, List<CopyInfo> Copies);
public record Availability(int BookId, string Title, int TotalCopies, int Available, int Reserved, int Borrowed);
public record UserInfo(int Id, string FullName, string Email);
public record ReservationInfo(Guid Id, int UserId, int BookId, string BookTitle, string Status,
    string? Note, int? BookCopyId, DateTime CreatedAt, DateTime UpdatedAt);
public record CreatedReservation(Guid ReservationId, string Status, string CorrelationId, string StatusUrl);

public record ApiResult<T>(bool Ok, int StatusCode, T? Data, string? Error);

/// <summary>Gọi Library API qua REST, có thử lại khi lỗi mạng tạm thời và gửi X-Correlation-ID.</summary>
public sealed class ApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public Task<ApiResult<UserInfo>> LoginAsync(string email, string password) =>
        SendAsync<UserInfo>(HttpMethod.Post, "/auth/login", new { email, password });

    public Task<ApiResult<object>> LogoutAsync() => SendAsync<object>(HttpMethod.Post, "/auth/logout");

    public Task<ApiResult<List<BookSummary>>> GetBooksAsync(string? search) =>
        SendAsync<List<BookSummary>>(HttpMethod.Get,
            string.IsNullOrWhiteSpace(search) ? "/books" : $"/books?search={Uri.EscapeDataString(search)}");

    public Task<ApiResult<BookDetail>> GetBookAsync(int id) => SendAsync<BookDetail>(HttpMethod.Get, $"/books/{id}");
    public Task<ApiResult<Availability>> GetAvailabilityAsync(int id) =>
        SendAsync<Availability>(HttpMethod.Get, $"/books/{id}/availability");
    public Task<ApiResult<List<UserInfo>>> GetUsersAsync() => SendAsync<List<UserInfo>>(HttpMethod.Get, "/users");

    public Task<ApiResult<CreatedReservation>> CreateReservationAsync(int userId, int bookId) =>
        SendAsync<CreatedReservation>(HttpMethod.Post, "/reservations", new { userId, bookId });

    public Task<ApiResult<ReservationInfo>> GetReservationAsync(Guid id) =>
        SendAsync<ReservationInfo>(HttpMethod.Get, $"/reservations/{id}");

    public Task<ApiResult<List<ReservationInfo>>> GetUserReservationsAsync(int userId) =>
        SendAsync<List<ReservationInfo>>(HttpMethod.Get, $"/users/{userId}/reservations");

    public Task<ApiResult<ReservationInfo>> BorrowAsync(Guid id) =>
        SendAsync<ReservationInfo>(HttpMethod.Post, $"/reservations/{id}/borrow");

    public Task<ApiResult<ReservationInfo>> ReturnAsync(Guid id) =>
        SendAsync<ReservationInfo>(HttpMethod.Post, $"/reservations/{id}/return");

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string url, object? body = null)
    {
        var correlationId = Guid.NewGuid().ToString("N");
        const int maxAttempts = 3;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(method, url);
                request.Headers.Add("X-Correlation-ID", correlationId);
                if (body is not null) request.Content = JsonContent.Create(body, options: Json);

                using var response = await http.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();

                if (response.IsSuccessStatusCode)
                    return new ApiResult<T>(true, (int)response.StatusCode,
                        JsonSerializer.Deserialize<T>(text, Json), null);

                return new ApiResult<T>(false, (int)response.StatusCode, default, ExtractError(text, response));
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && attempt < maxAttempts)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt)); // 1s, 2s rồi thử lại
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return new ApiResult<T>(false, 0, default, $"Không kết nối được tới API: {ex.Message}");
            }
        }
    }

    private static string ExtractError(string text, HttpResponseMessage response)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("error", out var e)) return e.GetString() ?? response.ReasonPhrase ?? "Lỗi";
        }
        catch (JsonException) { /* không phải JSON */ }
        return $"{(int)response.StatusCode} {response.ReasonPhrase}";
    }
}
