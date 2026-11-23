namespace SupportChat.Data.Entities;

/// <summary>
/// Tracks RabbitMQ EventIds already processed by HistoryWorker to ensure idempotent consumption
/// under at-least-once delivery semantics.
/// </summary>
public class ProcessedEvent
{
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public Guid ConversationId { get; set; }
    public DateTime ProcessedAt { get; set; }
}
