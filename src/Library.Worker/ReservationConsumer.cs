using System.Text.Json;
using Library.Shared.Data;
using Library.Shared.Messaging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace Library.Worker;

/// <summary>Consumer lắng nghe queue đặt mượn, xử lý từng message (prefetch = 1) rồi ack.</summary>
public sealed class ReservationConsumer(
    RabbitMqConnectionProvider provider,
    IServiceScopeFactory scopeFactory,
    IServiceProvider services,
    IConfiguration config,
    ILogger<ReservationConsumer> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await DatabaseInitializer.WaitUntilReadyAsync(services, stoppingToken);

        var connection = await provider.GetConnectionAsync(maxAttempts: int.MaxValue, stoppingToken);
        var channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);
        await RabbitTopology.DeclareAsync(channel, stoppingToken);
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 1, global: false, cancellationToken: stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, ea) => HandleAsync(channel, ea, stoppingToken);

        await channel.BasicConsumeAsync(queue: RabbitTopology.RequestQueue, autoAck: false,
            consumer: consumer, cancellationToken: stoppingToken);
        log.LogInformation("Worker đang lắng nghe queue {Queue}", RabbitTopology.RequestQueue);

        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) { /* tắt dịch vụ */ }

        try { await channel.CloseAsync(); } catch { /* bỏ qua */ }
    }

    private async Task HandleAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        // Không để exception thoát ra khỏi event handler (sẽ làm hỏng channel)
        try
        {
            ReservationRequestedMessage? msg;
            try { msg = JsonSerializer.Deserialize<ReservationRequestedMessage>(ea.Body.Span); }
            catch (JsonException ex)
            {
                log.LogError(ex, "Message sai định dạng, chuyển vào dead-letter queue");
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, CancellationToken.None);
                return;
            }

            if (msg is null)
            {
                await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, CancellationToken.None);
                return;
            }

            using var logScope = log.BeginScope(new Dictionary<string, object>
            {
                ["CorrelationId"] = msg.CorrelationId,
                ["ReservationId"] = msg.ReservationId
            });
            log.LogInformation("Nhận yêu cầu đặt mượn (user {UserId}, book {BookId})", msg.UserId, msg.BookId);

            var maxAttempts = config.GetValue("Worker:MaxAttempts", 3);
            Exception? last = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var processor = scope.ServiceProvider.GetRequiredService<ReservationProcessor>();
                    await processor.ProcessAsync(msg, ct);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, CancellationToken.None);
                    return;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Đang tắt: trả message lại queue để lần chạy sau xử lý
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: true, CancellationToken.None);
                    return;
                }
                catch (Exception ex)
                {
                    last = ex;
                    log.LogWarning("Xử lý lỗi lần {Attempt}/{Max}: {Message}", attempt, maxAttempts, ex.Message);
                    if (attempt < maxAttempts)
                        await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), ct); // 1s, 2s, 4s...
                }
            }

            // Hết số lần thử: ghi nhận thất bại và đẩy sang dead-letter queue
            log.LogError(last, "Xử lý thất bại sau {Max} lần, chuyển vào dead-letter queue", maxAttempts);
            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ReservationProcessor>()
                    .MarkFailedAsync(msg.ReservationId, "Lỗi hệ thống khi xử lý yêu cầu", CancellationToken.None);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Không cập nhật được trạng thái thất bại");
            }
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, CancellationToken.None);
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Lỗi không mong đợi trong consumer");
        }
    }
}
