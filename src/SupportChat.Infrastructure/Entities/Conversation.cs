using SupportChat.Contracts.Enums;

namespace SupportChat.Infrastructure.Entities;

public sealed class Conversation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Subject { get; set; } = string.Empty;
    public ConversationStatus Status { get; set; } = ConversationStatus.Waiting;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? JoinedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public string? ClosedBy { get; set; }
    public string? ResolutionNote { get; set; }

    public ICollection<Participant> Participants { get; set; } = new List<Participant>();
    public ICollection<ChatMessage> Messages { get; set; } = new List<ChatMessage>();
    public ConversationHistory? History { get; set; }
}
