namespace SupportChat.Contracts.Events;

public interface IIntegrationEvent
{
    Guid EventId { get; }
    string EventType { get; }
    DateTime OccurredAt { get; }
    Guid ConversationId { get; }
}

public sealed record ConversationCreatedEvent(
    Guid EventId,
    Guid ConversationId,
    string Title,
    string CustomerId,
    string CustomerName,
    DateTime CreatedAt
) : IIntegrationEvent
{
    public string EventType => nameof(ConversationCreatedEvent);
    public DateTime OccurredAt => CreatedAt;
}

public sealed record AgentJoinedEvent(
    Guid EventId,
    Guid ConversationId,
    string AgentId,
    string AgentName,
    DateTime JoinedAt
) : IIntegrationEvent
{
    public string EventType => nameof(AgentJoinedEvent);
    public DateTime OccurredAt => JoinedAt;
}

public sealed record MessageSentEvent(
    Guid EventId,
    Guid MessageId,
    Guid ConversationId,
    string SenderId,
    string SenderName,
    string SenderRole,
    string Content,
    DateTime SentAt
) : IIntegrationEvent
{
    public string EventType => nameof(MessageSentEvent);
    public DateTime OccurredAt => SentAt;
}

public sealed record ConversationClosedEvent(
    Guid EventId,
    Guid ConversationId,
    string ClosedBy,
    string ClosedByRole,
    string? Reason,
    DateTime ClosedAt
) : IIntegrationEvent
{
    public string EventType => nameof(ConversationClosedEvent);
    public DateTime OccurredAt => ClosedAt;
}
