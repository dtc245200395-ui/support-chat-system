using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using SupportChat.HistoryWorker.Services;
using SupportChat.Infrastructure.Messaging;
using SupportChat.Infrastructure.Persistence;
using SupportChat.Infrastructure.Runtime;

namespace SupportChat.HistoryWorker.Workers;

public sealed class RabbitMqHistoryWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqOptions> options,
    RuntimeInfrastructureState runtimeState,
    ILogger<RabbitMqHistoryWorker> logger) : BackgroundService
{
    private readonly RabbitMqOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("SupportChat.HistoryWorker starting. Exchange={Exchange}, Queue={Queue}",
            _options.ExchangeName, _options.HistoryQueueName);

        while (!stoppingToken.IsCancellationRequested)
        {
            var connectedToRabbit = await TryConsumeRabbitMqAsync(stoppingToken);
            if (!connectedToRabbit && !stoppingToken.IsCancellationRequested)
            {
                if (_options.FallbackToDatabaseQueue)
                {
                    await DrainFallbackQueueLoopAsync(TimeSpan.FromSeconds(10), stoppingToken);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
                }
            }
        }
    }

    private async Task<bool> TryConsumeRabbitMqAsync(CancellationToken stoppingToken)
    {
        IConnection? connection = null;
        IChannel? channel = null;

        try
        {
            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                RequestedConnectionTimeout = TimeSpan.FromMilliseconds(900)
            };

            connection = await factory.CreateConnectionAsync(stoppingToken);
            channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

            await channel.ExchangeDeclareAsync(
                exchange: _options.ExchangeName,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false,
                cancellationToken: stoppingToken);

            await channel.QueueDeclareAsync(
                queue: _options.HistoryQueueName,
                durable: true,
                exclusive: false,
                autoDelete: false,
                cancellationToken: stoppingToken);

            await channel.QueueBindAsync(
                queue: _options.HistoryQueueName,
                exchange: _options.ExchangeName,
                routingKey: "#",
                cancellationToken: stoppingToken);

            await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 10, global: false, cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, ea) =>
            {
                try
                {
                    var payload = Encoding.UTF8.GetString(ea.Body.ToArray());
                    using var scope = scopeFactory.CreateScope();
                    var processor = scope.ServiceProvider.GetRequiredService<HistoryEventProcessor>();
                    await processor.ProcessRawEventAsync(ea.RoutingKey, payload, stoppingToken);
                    await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken: stoppingToken);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Error processing RabbitMQ event {RoutingKey}", ea.RoutingKey);
                    await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken: stoppingToken);
                }
            };

            await channel.BasicConsumeAsync(
                queue: _options.HistoryQueueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            runtimeState.BrokerMode = "RabbitMQ";
            runtimeState.UsingDatabaseQueueFallback = false;
            runtimeState.LastBrokerError = null;
            logger.LogInformation("HistoryWorker connected to RabbitMQ at {Host}:{Port} and consuming queue {Queue}",
                _options.HostName, _options.Port, _options.HistoryQueueName);

            // Also drain any events buffered while RabbitMQ was temporarily offline
            await DrainPendingEventsOnceAsync(stoppingToken);

            while (!stoppingToken.IsCancellationRequested && connection.IsOpen && channel.IsOpen)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }

            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return true;
        }
        catch (Exception ex)
        {
            runtimeState.BrokerMode = "Database Queue (RabbitMQ Offline Fallback)";
            runtimeState.UsingDatabaseQueueFallback = true;
            runtimeState.LastBrokerError = ex.Message;
            logger.LogWarning("RabbitMQ not available at {Host}:{Port} ({Message}). HistoryWorker polling database queue fallback.",
                _options.HostName, _options.Port, ex.Message);
            return false;
        }
        finally
        {
            if (channel is not null)
            {
                try { await channel.DisposeAsync(); } catch { }
            }
            if (connection is not null)
            {
                try { await connection.DisposeAsync(); } catch { }
            }
        }
    }

    private async Task DrainFallbackQueueLoopAsync(TimeSpan duration, CancellationToken stoppingToken)
    {
        var until = DateTimeOffset.UtcNow.Add(duration);
        while (!stoppingToken.IsCancellationRequested && DateTimeOffset.UtcNow < until)
        {
            await DrainPendingEventsOnceAsync(stoppingToken);
            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }

    private async Task DrainPendingEventsOnceAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
            var processor = scope.ServiceProvider.GetRequiredService<HistoryEventProcessor>();

            var pending = await db.PendingEvents
                .Where(e => e.ProcessedAt == null)
                .OrderBy(e => e.CreatedAt)
                .Take(20)
                .ToListAsync(stoppingToken);

            if (pending.Count == 0) return;

            foreach (var item in pending)
            {
                try
                {
                    await processor.ProcessRawEventAsync(item.RoutingKey, item.PayloadJson, stoppingToken);
                    item.ProcessedAt = DateTimeOffset.UtcNow;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to process fallback pending event {EventId} ({RoutingKey})",
                        item.Id, item.RoutingKey);
                }
            }

            await db.SaveChangesAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Error while polling fallback event queue");
        }
    }
}
