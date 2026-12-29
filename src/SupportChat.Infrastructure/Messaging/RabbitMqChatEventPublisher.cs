using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using SupportChat.Infrastructure.Entities;
using SupportChat.Infrastructure.Persistence;
using SupportChat.Infrastructure.Runtime;

namespace SupportChat.Infrastructure.Messaging;

public sealed class RabbitMqChatEventPublisher : IChatEventPublisher, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly RabbitMqOptions _options;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RuntimeInfrastructureState _runtimeState;
    private readonly ILogger<RabbitMqChatEventPublisher> _logger;
    private readonly SemaphoreSlim _connectLock = new(1, 1);

    private IConnection? _connection;
    private IChannel? _channel;
    private DateTimeOffset _nextRetryAt = DateTimeOffset.MinValue;

    public RabbitMqChatEventPublisher(
        IOptions<RabbitMqOptions> options,
        IServiceScopeFactory scopeFactory,
        RuntimeInfrastructureState runtimeState,
        ILogger<RabbitMqChatEventPublisher> logger)
    {
        _options = options.Value;
        _scopeFactory = scopeFactory;
        _runtimeState = runtimeState;
        _logger = logger;
    }

    public async Task PublishAsync<TEvent>(
        string routingKey,
        TEvent payload,
        CancellationToken cancellationToken = default)
        where TEvent : class
    {
        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var body = Encoding.UTF8.GetBytes(json);

        var channel = await TryGetChannelAsync(cancellationToken);
        if (channel is not null)
        {
            try
            {
                var props = new BasicProperties
                {
                    ContentType = "application/json",
                    DeliveryMode = DeliveryModes.Persistent,
                    MessageId = Guid.NewGuid().ToString("N"),
                    Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                };

                await channel.BasicPublishAsync(
                    exchange: _options.ExchangeName,
                    routingKey: routingKey,
                    mandatory: false,
                    basicProperties: props,
                    body: body,
                    cancellationToken: cancellationToken);

                _runtimeState.BrokerMode = "RabbitMQ";
                _runtimeState.UsingDatabaseQueueFallback = false;
                _runtimeState.LastBrokerError = null;
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to publish {RoutingKey} to RabbitMQ. Falling back if enabled.", routingKey);
                _runtimeState.LastBrokerError = ex.Message;
                await ResetConnectionAsync();
            }
        }

        if (!_options.FallbackToDatabaseQueue)
        {
            throw new InvalidOperationException($"RabbitMQ broker at {_options.HostName}:{_options.Port} is unavailable.");
        }

        _runtimeState.BrokerMode = "Database Queue (RabbitMQ Offline Fallback)";
        _runtimeState.UsingDatabaseQueueFallback = true;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
        db.PendingEvents.Add(new PendingEventRecord
        {
            RoutingKey = routingKey,
            PayloadJson = json,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task<IChannel?> TryGetChannelAsync(CancellationToken cancellationToken)
    {
        if (_channel is { IsOpen: true } && _connection is { IsOpen: true })
        {
            return _channel;
        }

        if (DateTimeOffset.UtcNow < _nextRetryAt)
        {
            return null;
        }

        await _connectLock.WaitAsync(cancellationToken);
        try
        {
            if (_channel is { IsOpen: true } && _connection is { IsOpen: true })
            {
                return _channel;
            }

            if (DateTimeOffset.UtcNow < _nextRetryAt)
            {
                return null;
            }

            var factory = new ConnectionFactory
            {
                HostName = _options.HostName,
                Port = _options.Port,
                UserName = _options.UserName,
                Password = _options.Password,
                VirtualHost = _options.VirtualHost,
                RequestedConnectionTimeout = TimeSpan.FromMilliseconds(900)
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _channel = await _connection.CreateChannelAsync(cancellationToken: cancellationToken);
            await _channel.ExchangeDeclareAsync(
                exchange: _options.ExchangeName,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false,
                cancellationToken: cancellationToken);

            _runtimeState.BrokerMode = "RabbitMQ";
            _runtimeState.UsingDatabaseQueueFallback = false;
            _runtimeState.LastBrokerError = null;
            _logger.LogInformation("Connected to RabbitMQ exchange {Exchange} at {Host}:{Port}",
                _options.ExchangeName, _options.HostName, _options.Port);
            return _channel;
        }
        catch (Exception ex)
        {
            _nextRetryAt = DateTimeOffset.UtcNow.AddSeconds(10);
            _runtimeState.BrokerMode = "Database Queue (RabbitMQ Offline Fallback)";
            _runtimeState.UsingDatabaseQueueFallback = true;
            _runtimeState.LastBrokerError = ex.Message;
            _logger.LogWarning("RabbitMQ at {Host}:{Port} not reachable ({Message}); using database queue fallback for HistoryWorker.",
                _options.HostName, _options.Port, ex.Message);
            await ResetConnectionAsync();
            return null;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    private async Task ResetConnectionAsync()
    {
        if (_channel is not null)
        {
            try { await _channel.DisposeAsync(); } catch { }
            _channel = null;
        }

        if (_connection is not null)
        {
            try { await _connection.DisposeAsync(); } catch { }
            _connection = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ResetConnectionAsync();
        _connectLock.Dispose();
    }
}
