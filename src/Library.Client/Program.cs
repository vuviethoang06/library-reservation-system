using System.Text;
using Library.Client;

Console.OutputEncoding = Encoding.UTF8;
Console.InputEncoding = Encoding.UTF8;

var baseUrl = Environment.GetEnvironmentVariable("LIBRARY_API_URL") ?? "http://localhost:8080";
var api = new ApiClient(new HttpClient { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(10) });

Console.WriteLine($"=== HỆ THỐNG THƯ VIỆN & ĐẶT MƯỢN SÁCH === (API: {baseUrl})");

// Đăng nhập (cookie phiên được HttpClient giữ lại cho các lời gọi sau)
var currentUser = await LoginAsync();

while (true)
{
    Console.WriteLine();
    Console.WriteLine($"Người dùng hiện tại: [{currentUser.Id}] {currentUser.FullName}");
    Console.WriteLine("1. Danh sách sách (có tìm kiếm)");
    Console.WriteLine("2. Chi tiết sách");
    Console.WriteLine("3. Số bản đang khả dụng của một cuốn sách");
    Console.WriteLine("4. Gửi yêu cầu đặt mượn sách");
    Console.WriteLine("5. Tra cứu trạng thái yêu cầu đặt mượn");
    Console.WriteLine("6. Danh sách sách đã đặt / đang mượn của tôi");
    Console.WriteLine("7. Nhận sách (Reserved -> Borrowed)");
    Console.WriteLine("8. Trả sách (Borrowed -> Returned)");
    Console.WriteLine("9. Đăng xuất / đăng nhập tài khoản khác");
    Console.WriteLine("0. Thoát");
    Console.Write("Chọn: ");

    var choice = Console.ReadLine();
    if (choice is null) break;

    switch (choice.Trim())
    {
        case "1": await ListBooksAsync(); break;
        case "2": await ShowBookAsync(); break;
        case "3": await ShowAvailabilityAsync(); break;
        case "4": await ReserveAsync(); break;
        case "5": await ShowReservationAsync(); break;
        case "6": await ListMyReservationsAsync(); break;
        case "7": await TransitionAsync(borrow: true); break;
        case "8": await TransitionAsync(borrow: false); break;
        case "9": await api.LogoutAsync(); currentUser = await LoginAsync(); break;
        case "0": return;
        default: Console.WriteLine("Lựa chọn không hợp lệ."); break;
    }
}

// ---------------- Chức năng ----------------

async Task ListBooksAsync()
{
    Console.Write("Từ khóa tìm kiếm (bỏ trống = tất cả): ");
    var r = await api.GetBooksAsync(Console.ReadLine());
    if (!Check(r)) return;

    Console.WriteLine($"{"ID",-4}{"Tên sách",-42}{"Tác giả",-22}{"Còn/Tổng",-10}");
    foreach (var b in r.Data!)
        Console.WriteLine($"{b.Id,-4}{Trunc(b.Title, 40),-42}{Trunc(b.Author, 20),-22}{b.AvailableCopies}/{b.TotalCopies}");
}

async Task ShowBookAsync()
{
    var id = ReadInt("ID sách: ");
    var r = await api.GetBookAsync(id);
    if (!Check(r)) return;

    var b = r.Data!;
    Console.WriteLine($"[{b.Id}] {b.Title} - {b.Author} (ISBN {b.Isbn})");
    Console.WriteLine($"Mô tả: {b.Description}");
    Console.WriteLine($"Số bản: {b.AvailableCopies} khả dụng / {b.TotalCopies} tổng");
    foreach (var c in b.Copies) Console.WriteLine($"  - {c.Barcode}: {c.Status}");
}

async Task ShowAvailabilityAsync()
{
    var r = await api.GetAvailabilityAsync(ReadInt("ID sách: "));
    if (!Check(r)) return;
    var a = r.Data!;
    Console.WriteLine($"{a.Title}: khả dụng {a.Available}, đã giữ {a.Reserved}, đang mượn {a.Borrowed}, tổng {a.TotalCopies}");
}

async Task ReserveAsync()
{
    var bookId = ReadInt("ID sách muốn đặt mượn: ");
    var r = await api.CreateReservationAsync(currentUser.Id, bookId);
    if (!Check(r)) return;

    var id = r.Data!.ReservationId;
    Console.WriteLine($"Đã gửi yêu cầu (HTTP {r.StatusCode}). Mã yêu cầu: {id}");
    Console.WriteLine("Đang chờ Worker xử lý...");

    // Polling trạng thái cho tới khi rời Pending
    for (var i = 0; i < 20; i++)
    {
        await Task.Delay(1000);
        var s = await api.GetReservationAsync(id);
        if (!s.Ok) continue;
        Console.WriteLine($"  [{i + 1}s] Trạng thái: {s.Data!.Status}");
        if (s.Data.Status != "Pending")
        {
            Console.WriteLine($"Kết quả: {s.Data.Status} - {s.Data.Note}");
            return;
        }
    }
    Console.WriteLine("Yêu cầu vẫn đang chờ xử lý, hãy tra cứu lại bằng chức năng 5.");
}

async Task ShowReservationAsync()
{
    var id = ReadGuid("Mã yêu cầu: ");
    var r = await api.GetReservationAsync(id);
    if (!Check(r)) return;
    PrintReservation(r.Data!);
}

async Task ListMyReservationsAsync()
{
    var r = await api.GetUserReservationsAsync(currentUser.Id);
    if (!Check(r)) return;
    if (r.Data!.Count == 0) { Console.WriteLine("Chưa có yêu cầu nào."); return; }
    foreach (var x in r.Data) PrintReservation(x);
}

async Task TransitionAsync(bool borrow)
{
    var id = ReadGuid("Mã yêu cầu: ");
    var r = borrow ? await api.BorrowAsync(id) : await api.ReturnAsync(id);
    if (!Check(r)) return;
    PrintReservation(r.Data!);
}

// ---------------- Tiện ích ----------------

async Task<UserInfo> LoginAsync()
{
    Console.WriteLine("Đăng nhập (tài khoản demo: an.nguyen@example.com / 123456)");
    while (true)
    {
        Console.Write("Email: ");
        var email = Console.ReadLine();
        if (email is null) Environment.Exit(0);
        Console.Write("Mật khẩu: ");
        var password = ReadPassword();

        var r = await api.LoginAsync(email.Trim(), password);
        if (r.Ok) { Console.WriteLine($"Xin chào {r.Data!.FullName}!"); return r.Data; }
        Console.WriteLine($"Đăng nhập thất bại: {r.Error}");
        if (r.StatusCode == 0) Environment.Exit(1); // không kết nối được API
    }
}

string ReadPassword()
{
    if (Console.IsInputRedirected) return Console.ReadLine() ?? "";
    var sb = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter) { Console.WriteLine(); return sb.ToString(); }
        if (key.Key == ConsoleKey.Backspace) { if (sb.Length > 0) sb.Length--; }
        else if (!char.IsControl(key.KeyChar)) sb.Append(key.KeyChar);
    }
}

bool Check<T>(ApiResult<T> r)
{
    if (r.Ok) return true;
    Console.WriteLine($"Lỗi: {r.Error}");
    return false;
}

void PrintReservation(ReservationInfo r) =>
    Console.WriteLine($"- {r.Id} | {r.BookTitle} | {r.Status} | {r.Note} | cập nhật {r.UpdatedAt.ToLocalTime():dd/MM/yyyy HH:mm:ss}");

int ReadInt(string prompt)
{
    while (true)
    {
        Console.Write(prompt);
        var line = Console.ReadLine();
        if (line is null) Environment.Exit(0);
        if (int.TryParse(line, out var v)) return v;
        Console.WriteLine("Vui lòng nhập số.");
    }
}

Guid ReadGuid(string prompt)
{
    while (true)
    {
        Console.Write(prompt);
        var line = Console.ReadLine();
        if (line is null) Environment.Exit(0);
        if (Guid.TryParse(line, out var v)) return v;
        Console.WriteLine("Mã không hợp lệ.");
    }
}

string Trunc(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

