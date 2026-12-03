using SupportChat.Contracts.Events;

namespace SupportChat.Api.Services;

public interface IRabbitMqPublisher
{
    Task PublishAsync<TEvent>(string routingKey, TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent;
}
