using SupportChat.Contracts.Enums;

namespace SupportChat.Contracts.Events;

public static class EventRoutingKeys
{
    public const string ConversationCreated = "conversation.created";
    public const string ConversationJoined = "conversation.joined";
    public const string MessageSent = "message.sent";
    public const string ConversationClosed = "conversation.closed";
}

public sealed record ConversationCreatedEvent(
    Guid EventId,
    Guid ConversationId,
    string Subject,
    string CustomerId,
    string CustomerName,
    DateTimeOffset OccurredAt);

public sealed record ConversationJoinedEvent(
    Guid EventId,
    Guid ConversationId,
    string AgentId,
    string AgentName,
    DateTimeOffset OccurredAt);

public sealed record MessageSentEvent(
    Guid EventId,
    Guid MessageId,
    Guid ConversationId,
    string SenderId,
    string SenderName,
    ParticipantRole SenderRole,
    string Content,
    DateTimeOffset OccurredAt);

public sealed record ConversationClosedEvent(
    Guid EventId,
    Guid ConversationId,
    string ClosedBy,
    string? ResolutionNote,
    DateTimeOffset OccurredAt);
