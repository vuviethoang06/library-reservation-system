using System.Text.Json.Serialization;
using Library.Api;
using Microsoft.AspNetCore.Authentication.Cookies;
using Library.Shared;
using Library.Shared.Data;

var builder = WebApplication.CreateBuilder(args);

// Structured logging (JSON) + scope để mỗi dòng log mang CorrelationId
builder.Logging.ClearProviders();
builder.Logging.AddJsonConsole(o =>
{
    o.IncludeScopes = true;
    o.UseUtcTimestamp = true;
    o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ ";
});

builder.Services.AddLibraryInfrastructure(builder.Configuration, "library-api");
builder.Services.AddSingleton<ReservationPublisher>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Xác thực bằng cookie (HttpOnly). API trả 401/403 thay vì chuyển hướng.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(o =>
{
    o.Cookie.Name = "library.auth";
    o.Cookie.HttpOnly = true;
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromHours(8);
    o.SlidingExpiration = true;
    o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
    o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
});
builder.Services.AddAuthorization();

var app = builder.Build();

// Tạo schema + seed dữ liệu (có retry nếu PostgreSQL chưa sẵn sàng)
await DatabaseInitializer.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);

// Correlation ID: nhận từ header X-Correlation-ID hoặc tự sinh; trả lại trong response
app.Use(async (ctx, next) =>
{
    var cid = ctx.Request.Headers["X-Correlation-ID"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(cid)) cid = Guid.NewGuid().ToString("N");
    ctx.Items["CorrelationId"] = cid;
    ctx.Response.Headers["X-Correlation-ID"] = cid;

    using (app.Logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = cid }))
    {
        await next();
    }
});

// Giao diện web (wwwroot/index.html) phục vụ tại http://localhost:8080
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapLibraryEndpoints();
app.Run();
