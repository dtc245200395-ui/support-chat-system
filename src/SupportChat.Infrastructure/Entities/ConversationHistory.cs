using SupportChat.Contracts.Enums;

namespace SupportChat.Infrastructure.Entities;

public sealed class ConversationHistory
{
    public Guid ConversationId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? AgentName { get; set; }
    public ConversationStatus Status { get; set; } = ConversationStatus.Waiting;
    public int TotalMessages { get; set; }
    public int CustomerMessages { get; set; }
    public int AgentMessages { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? FirstAgentMessageAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public double? FirstResponseSeconds { get; set; }
    public double? DurationSeconds { get; set; }
    public string? LastMessagePreview { get; set; }
    public DateTimeOffset LastUpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public Conversation Conversation { get; set; } = null!;
    public ICollection<ConversationAuditEvent> AuditEvents { get; set; } = new List<ConversationAuditEvent>();
}
