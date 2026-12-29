namespace SupportChat.Infrastructure.Messaging;

public interface IChatEventPublisher
{
    Task PublishAsync<TEvent>(string routingKey, TEvent payload, CancellationToken cancellationToken = default)
        where TEvent : class;
}
