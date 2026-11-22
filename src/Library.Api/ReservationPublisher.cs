using System.Text.Json;
using Library.Shared.Messaging;
using RabbitMQ.Client;

namespace Library.Api;

/// <summary>Đẩy yêu cầu đặt mượn vào RabbitMQ (message bền vững, queue durable).</summary>
public sealed class ReservationPublisher(RabbitMqConnectionProvider provider, ILogger<ReservationPublisher> log)
{
    public async Task PublishAsync(ReservationRequestedMessage message, CancellationToken ct)
    {
        // Thử lại vài lần khi broker đang khởi động lại / mất kết nối tạm thời
        const int maxAttempts = 3;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var connection = await provider.GetConnectionAsync(maxAttempts: 2, ct);
                await using var channel = await connection.CreateChannelAsync(cancellationToken: ct);
                await RabbitTopology.DeclareAsync(channel, ct);

                var body = JsonSerializer.SerializeToUtf8Bytes(message);
                var props = new BasicProperties
                {
                    Persistent = true,
                    ContentType = "application/json",
                    CorrelationId = message.CorrelationId,
                    MessageId = message.ReservationId.ToString()
                };

                await channel.BasicPublishAsync(exchange: "", routingKey: RabbitTopology.RequestQueue,
                    mandatory: false, basicProperties: props, body: body, cancellationToken: ct);

                log.LogInformation("Đã đẩy yêu cầu {ReservationId} vào queue {Queue}",
                    message.ReservationId, RabbitTopology.RequestQueue);
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts && !ct.IsCancellationRequested)
            {
                log.LogWarning("Publish thất bại (lần {Attempt}): {Message}. Thử lại...", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }
}
