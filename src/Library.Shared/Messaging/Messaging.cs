using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace Library.Shared.Messaging;

/// <summary>Thông điệp "có yêu cầu đặt mượn mới" gửi từ API sang Worker.</summary>
public record ReservationRequestedMessage(
    Guid ReservationId, int UserId, int BookId, string CorrelationId, DateTime RequestedAtUtc);

public class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string User { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string ClientName { get; set; } = "library-service";

    public static RabbitMqOptions From(IConfiguration c, string clientName) => new()
    {
        Host = c["RabbitMq:Host"] ?? "localhost",
        Port = int.TryParse(c["RabbitMq:Port"], out var p) ? p : 5672,
        User = c["RabbitMq:User"] ?? "guest",
        Password = c["RabbitMq:Password"] ?? "guest",
        VirtualHost = c["RabbitMq:VirtualHost"] ?? "/",
        ClientName = clientName
    };
}

/// <summary>Khai báo queue/exchange dùng chung để cả API và Worker đều khai báo giống nhau.</summary>
public static class RabbitTopology
{
    public const string RequestQueue = "library.reservation.requests";
    public const string DeadLetterExchange = "library.dlx";
    public const string DeadLetterQueue = "library.reservation.requests.dlq";
    public const string DeadLetterRoutingKey = "reservation.dead";

    public static async Task DeclareAsync(IChannel channel, CancellationToken ct)
    {
        await channel.ExchangeDeclareAsync(exchange: DeadLetterExchange, type: ExchangeType.Direct,
            durable: true, autoDelete: false, cancellationToken: ct);

        await channel.QueueDeclareAsync(queue: DeadLetterQueue, durable: true, exclusive: false,
            autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync(queue: DeadLetterQueue, exchange: DeadLetterExchange,
            routingKey: DeadLetterRoutingKey, cancellationToken: ct);

        var args = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = DeadLetterExchange,
            ["x-dead-letter-routing-key"] = DeadLetterRoutingKey
        };
        await channel.QueueDeclareAsync(queue: RequestQueue, durable: true, exclusive: false,
            autoDelete: false, arguments: args, cancellationToken: ct);
    }
}

/// <summary>
/// Giữ một kết nối RabbitMQ dùng chung. Tự thử lại khi broker chưa sẵn sàng;
/// khi đang chạy mà mất kết nối thì thư viện tự khôi phục (AutomaticRecovery).
/// </summary>
public sealed class RabbitMqConnectionProvider(RabbitMqOptions options, ILogger<RabbitMqConnectionProvider> logger)
    : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;

    private readonly ConnectionFactory _factory = new()
    {
        HostName = options.Host,
        Port = options.Port,
        UserName = options.User,
        Password = options.Password,
        VirtualHost = options.VirtualHost,
        ClientProvidedName = options.ClientName,
        AutomaticRecoveryEnabled = true,
        TopologyRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
    };

    public async Task<IConnection> GetConnectionAsync(int maxAttempts, CancellationToken ct)
    {
        if (_connection is { IsOpen: true }) return _connection;

        await _lock.WaitAsync(ct);
        try
        {
            if (_connection is { IsOpen: true }) return _connection;

            if (_connection is not null)
            {
                try { await _connection.DisposeAsync(); } catch { /* bỏ qua */ }
                _connection = null;
            }

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    _connection = await _factory.CreateConnectionAsync(ct);
                    logger.LogInformation("Đã kết nối RabbitMQ tại {Host}:{Port}", options.Host, options.Port);
                    return _connection;
                }
                catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
                {
                    logger.LogWarning("Chưa kết nối được RabbitMQ (lần {Attempt}): {Message}", attempt, ex.Message);
                    await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * attempt, 10)), ct);
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); } catch { /* bỏ qua */ }
        }
        _lock.Dispose();
    }
}
