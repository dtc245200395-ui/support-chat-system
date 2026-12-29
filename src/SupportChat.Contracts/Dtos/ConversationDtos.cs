using SupportChat.Contracts.Enums;

namespace SupportChat.Contracts.Dtos;

public sealed record CreateConversationRequest(
    string CustomerName,
    string? CustomerEmail,
    string Subject,
    string? InitialMessage);

public sealed record JoinConversationRequest(
    string AgentName,
    string? AgentId);

public sealed record SendMessageRequest(
    string SenderId,
    string SenderName,
    ParticipantRole SenderRole,
    string Content);

public sealed record CloseConversationRequest(
    string? ClosedBy,
    string? ResolutionNote);

public sealed record ParticipantDto(
    Guid Id,
    string ExternalId,
    string DisplayName,
    ParticipantRole Role,
    DateTimeOffset JoinedAt);

public sealed record MessageDto(
    Guid Id,
    Guid ConversationId,
    string SenderId,
    string SenderName,
    ParticipantRole SenderRole,
    string Content,
    DateTimeOffset SentAt);

public sealed record AuditEventDto(
    Guid Id,
    string EventType,
    string Summary,
    DateTimeOffset OccurredAt,
    DateTimeOffset ProcessedAt);

public sealed record ConversationHistoryDto(
    Guid ConversationId,
    ConversationStatus Status,
    int TotalMessages,
    int CustomerMessages,
    int AgentMessages,
    double? FirstResponseSeconds,
    double? DurationSeconds,
    DateTimeOffset LastUpdatedAt,
    string? LastMessagePreview,
    IReadOnlyList<AuditEventDto> AuditTrail);

public sealed record ConversationSummaryDto(
    Guid Id,
    string Subject,
    string CustomerName,
    string? AgentName,
    ConversationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? JoinedAt,
    DateTimeOffset? ClosedAt,
    int MessageCount,
    string? LastMessagePreview);

public sealed record ConversationDetailDto(
    Guid Id,
    string Subject,
    ConversationStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? JoinedAt,
    DateTimeOffset? ClosedAt,
    string? ClosedBy,
    string? ResolutionNote,
    IReadOnlyList<ParticipantDto> Participants,
    IReadOnlyList<MessageDto> Messages,
    ConversationHistoryDto? History);
