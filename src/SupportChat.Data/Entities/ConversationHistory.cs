using SupportChat.Data.Enums;

namespace SupportChat.Data.Entities;

public class ConversationHistory
{
    public Guid ConversationId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? AgentName { get; set; }
    public ConversationStatus Status { get; set; } = ConversationStatus.Waiting;
    public int TotalMessages { get; set; }
    public int CustomerMessageCount { get; set; }
    public int AgentMessageCount { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? JoinedAt { get; set; }
    public DateTime? FirstMessageAt { get; set; }
    public DateTime? LastMessageAt { get; set; }
    public string? LastMessagePreview { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? ClosedBy { get; set; }
    public string? CloseReason { get; set; }
    public double? WaitTimeSeconds { get; set; }
    public double? DurationSeconds { get; set; }
    public DateTime UpdatedAt { get; set; }

    public Conversation? Conversation { get; set; }
}
