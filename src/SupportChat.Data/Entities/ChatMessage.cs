using SupportChat.Data.Enums;

namespace SupportChat.Data.Entities;

public class ChatMessage
{
    public Guid Id { get; set; }
    public Guid ConversationId { get; set; }
    public string SenderId { get; set; } = string.Empty;
    public string SenderName { get; set; } = string.Empty;
    public ParticipantRole SenderRole { get; set; }
    public string Content { get; set; } = string.Empty;
    public DateTime SentAt { get; set; }
    public DateTime PersistedAt { get; set; }

    public Conversation? Conversation { get; set; }
}
