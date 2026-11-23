using SupportChat.Data.Enums;

namespace SupportChat.Data.Entities;

public class Conversation
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CustomerId { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? AgentId { get; set; }
    public string? AgentName { get; set; }
    public ConversationStatus Status { get; set; } = ConversationStatus.Waiting;
    public DateTime CreatedAt { get; set; }
    public DateTime? JoinedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string? CloseReason { get; set; }

    /// <summary>
    /// Optimistic concurrency stamp to prevent two agents from claiming the same Waiting session concurrently.
    /// </summary>
    public Guid ConcurrencyStamp { get; set; } = Guid.NewGuid();

    public ICollection<Participant> Participants { get; set; } = new List<Participant>();
    public ICollection<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    public ConversationHistory? History { get; set; }
}
