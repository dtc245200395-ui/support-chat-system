namespace SupportChat.Infrastructure.Entities;

public sealed class PendingEventRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string RoutingKey { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
}
