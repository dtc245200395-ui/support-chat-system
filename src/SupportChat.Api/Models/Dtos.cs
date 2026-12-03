using System.ComponentModel.DataAnnotations;
using SupportChat.Data.Enums;

namespace SupportChat.Api.Models;

public sealed record CreateConversationRequest(
    [Required, MaxLength(100)] string CustomerId,
    [Required, MaxLength(150)] string CustomerName,
    [MaxLength(200)] string? Title
);

public sealed record JoinConversationRequest(
    [Required, MaxLength(100)] string AgentId,
    [Required, MaxLength(150)] string AgentName
);

public sealed record CloseConversationRequest(
    [Required, MaxLength(150)] string ClosedBy,
    [MaxLength(20)] string ClosedByRole = "Agent",
    [MaxLength(500)] string? Reason = null
);

public sealed record SendMessagePayload(
    Guid ConversationId,
    string SenderId,
    string SenderName,
    string SenderRole,
    string Content
);

public sealed record RealtimeMessageDto(
    Guid MessageId,
    Guid ConversationId,
    string SenderId,
    string SenderName,
    string SenderRole,
    string Content,
    DateTime SentAt
);

public sealed record ParticipantDto(
    Guid Id,
    string UserId,
    string DisplayName,
    ParticipantRole Role,
    DateTime JoinedAt,
    DateTime? LeftAt
);

public sealed record ConversationHistoryDto(
    int TotalMessages,
    int CustomerMessageCount,
    int AgentMessageCount,
    DateTime? FirstMessageAt,
    DateTime? LastMessageAt,
    string? LastMessagePreview,
    double? WaitTimeSeconds,
    double? DurationSeconds,
    string? ClosedBy,
    string? CloseReason,
    DateTime UpdatedAt
);

public sealed record ConversationSummaryDto(
    Guid Id,
    string Title,
    string CustomerId,
    string CustomerName,
    string? AgentId,
    string? AgentName,
    ConversationStatus Status,
    DateTime CreatedAt,
    DateTime? JoinedAt,
    DateTime? ClosedAt,
    string? CloseReason,
    int TotalMessages,
    string? LastMessagePreview,
    double? DurationSeconds
);

public sealed record ConversationDetailDto(
    Guid Id,
    string Title,
    string CustomerId,
    string CustomerName,
    string? AgentId,
    string? AgentName,
    ConversationStatus Status,
    DateTime CreatedAt,
    DateTime? JoinedAt,
    DateTime? ClosedAt,
    string? CloseReason,
    IReadOnlyList<ParticipantDto> Participants,
    ConversationHistoryDto? History
);

public sealed record MessageDto(
    Guid Id,
    Guid ConversationId,
    string SenderId,
    string SenderName,
    ParticipantRole SenderRole,
    string Content,
    DateTime SentAt,
    DateTime PersistedAt
);

public sealed record ServiceResult<T>(
    bool IsSuccess,
    T? Data,
    int StatusCode,
    string? ErrorMessage = null
)
{
    public static ServiceResult<T> Ok(T data, int statusCode = 200) => new(true, data, statusCode);
    public static ServiceResult<T> Fail(int statusCode, string errorMessage) => new(false, default, statusCode, errorMessage);
}
