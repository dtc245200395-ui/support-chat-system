using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using SupportChat.Contracts;
using SupportChat.Contracts.Events;
using SupportChat.HistoryWorker.Options;
using SupportChat.HistoryWorker.Services;

namespace SupportChat.HistoryWorker.Workers;

public sealed class HistoryConsumerWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<RabbitMqWorkerOptions> options,
    ILogger<HistoryConsumerWorker> logger
) : BackgroundService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly RabbitMqWorkerOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("SupportChat HistoryWorker starting...");

        while (!stoppingToken.IsCancellationRequested)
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
                    AutomaticRecoveryEnabled = true,
                    NetworkRecoveryInterval = TimeSpan.FromSeconds(5)
                };

                connection = await factory.CreateConnectionAsync("support-chat-history-worker", stoppingToken);
                channel = await connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await DeclareTopologyAsync(channel, stoppingToken);

                // Fair dispatch across multiple worker instances
                await channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: _options.PrefetchCount,
                    global: false,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(channel);
                consumer.ReceivedAsync += async (_, ea) =>
                {
                    await HandleMessageAsync(channel, ea, stoppingToken);
                };

                await channel.BasicConsumeAsync(
                    queue: RabbitMqConstants.HistoryQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "HistoryWorker connected to RabbitMQ ({Host}:{Port}) and listening on queue '{Queue}'",
                    _options.HostName, _options.Port, RabbitMqConstants.HistoryQueue);

                // Keep running until cancellation or connection drop
                var connectionClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                connection.ConnectionShutdownAsync += (_, args) =>
                {
                    logger.LogWarning("RabbitMQ connection shut down: {Reason}", args.ReplyText);
                    connectionClosed.TrySetResult();
                    return Task.CompletedTask;
                };

                using var reg = stoppingToken.Register(() => connectionClosed.TrySetResult());
                await connectionClosed.Task;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "HistoryWorker connection to RabbitMQ failed. Retrying in 3 seconds...");
                await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.DisposeAsync();
                }

                if (connection is not null)
                {
                    await connection.DisposeAsync();
                }
            }
        }

        logger.LogInformation("SupportChat HistoryWorker stopped.");
    }

    private static async Task DeclareTopologyAsync(IChannel channel, CancellationToken cancellationToken)
    {
        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.DeadLetterExchange,
            type: ExchangeType.Fanout,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.DeadLetterQueue,
            exchange: RabbitMqConstants.DeadLetterExchange,
            routingKey: string.Empty,
            cancellationToken: cancellationToken);

        await channel.ExchangeDeclareAsync(
            exchange: RabbitMqConstants.EventsExchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false,
            cancellationToken: cancellationToken);

        var queueArgs = new Dictionary<string, object?>
        {
            ["x-dead-letter-exchange"] = RabbitMqConstants.DeadLetterExchange
        };

        await channel.QueueDeclareAsync(
            queue: RabbitMqConstants.HistoryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: queueArgs,
            cancellationToken: cancellationToken);

        await channel.QueueBindAsync(
            queue: RabbitMqConstants.HistoryQueue,
            exchange: RabbitMqConstants.EventsExchange,
            routingKey: RabbitMqConstants.RoutingKeyAllChatEvents,
            cancellationToken: cancellationToken);
    }

    private async Task HandleMessageAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken cancellationToken)
    {
        var json = Encoding.UTF8.GetString(ea.Body.ToArray());
        var routingKey = ea.RoutingKey;

        try
        {
            using var scope = scopeFactory.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<IHistoryEventProcessor>();

            switch (routingKey)
            {
                case RabbitMqConstants.RoutingKeyConversationCreated:
                {
                    var evt = DeserializeRequired<ConversationCreatedEvent>(json);
                    await processor.ProcessConversationCreatedAsync(evt, cancellationToken);
                    break;
                }
                case RabbitMqConstants.RoutingKeyAgentJoined:
                {
                    var evt = DeserializeRequired<AgentJoinedEvent>(json);
                    await processor.ProcessAgentJoinedAsync(evt, cancellationToken);
                    break;
                }
                case RabbitMqConstants.RoutingKeyMessageSent:
                {
                    var evt = DeserializeRequired<MessageSentEvent>(json);
                    await processor.ProcessMessageSentAsync(evt, cancellationToken);
                    break;
                }
                case RabbitMqConstants.RoutingKeyConversationClosed:
                {
                    var evt = DeserializeRequired<ConversationClosedEvent>(json);
                    await processor.ProcessConversationClosedAsync(evt, cancellationToken);
                    break;
                }
                default:
                {
                    logger.LogWarning("Unhandled routing key '{RoutingKey}'. Acknowledging message.", routingKey);
                    break;
                }
            }

            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false, cancellationToken);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Malformed JSON payload for routing key '{RoutingKey}'. Sending to DLQ.", routingKey);
            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: false, cancellationToken);
        }
        catch (Exception ex)
        {
            var shouldRequeue = !ea.Redelivered;
            logger.LogError(
                ex,
                "Error processing message on routing key '{RoutingKey}' (Redelivered={Redelivered}). Requeue={Requeue}",
                routingKey, ea.Redelivered, shouldRequeue);

            await channel.BasicNackAsync(ea.DeliveryTag, multiple: false, requeue: shouldRequeue, cancellationToken);
        }
    }

    private static T DeserializeRequired<T>(string json)
    {
        return JsonSerializer.Deserialize<T>(json, JsonOptions)
            ?? throw new JsonException($"Deserialized {typeof(T).Name} was null.");
    }
}
