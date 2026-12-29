using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SupportChat.Contracts.Enums;
using SupportChat.Contracts.Events;
using SupportChat.Infrastructure.Entities;
using SupportChat.Infrastructure.Persistence;

namespace SupportChat.HistoryWorker.Services;

public sealed class HistoryEventProcessor(
    SupportChatDbContext dbContext,
    ILogger<HistoryEventProcessor> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task ProcessRawEventAsync(
        string routingKey,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        switch (routingKey)
        {
            case EventRoutingKeys.ConversationCreated:
                var created = JsonSerializer.Deserialize<ConversationCreatedEvent>(payloadJson, JsonOptions);
                if (created is not null) await HandleCreatedAsync(created, cancellationToken);
                break;

            case EventRoutingKeys.ConversationJoined:
                var joined = JsonSerializer.Deserialize<ConversationJoinedEvent>(payloadJson, JsonOptions);
                if (joined is not null) await HandleJoinedAsync(joined, cancellationToken);
                break;

            case EventRoutingKeys.MessageSent:
                var messageSent = JsonSerializer.Deserialize<MessageSentEvent>(payloadJson, JsonOptions);
                if (messageSent is not null) await HandleMessageSentAsync(messageSent, cancellationToken);
                break;

            case EventRoutingKeys.ConversationClosed:
                var closed = JsonSerializer.Deserialize<ConversationClosedEvent>(payloadJson, JsonOptions);
                if (closed is not null) await HandleClosedAsync(closed, cancellationToken);
                break;

            default:
                logger.LogWarning("Unknown routing key received by HistoryWorker: {RoutingKey}", routingKey);
                break;
        }
    }

    public async Task HandleCreatedAsync(ConversationCreatedEvent evt, CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken)) return;

        var history = await dbContext.ConversationHistories
            .FirstOrDefaultAsync(h => h.ConversationId == evt.ConversationId, cancellationToken);

        if (history is null)
        {
            history = new ConversationHistory
            {
                ConversationId = evt.ConversationId,
                Subject = evt.Subject,
                CustomerName = evt.CustomerName,
                Status = ConversationStatus.Waiting,
                CreatedAt = evt.OccurredAt,
                LastUpdatedAt = DateTimeOffset.UtcNow
            };
            dbContext.ConversationHistories.Add(history);
        }
        else
        {
            history.Subject = evt.Subject;
            history.CustomerName = evt.CustomerName;
            history.LastUpdatedAt = DateTimeOffset.UtcNow;
        }

        dbContext.ConversationAuditEvents.Add(new ConversationAuditEvent
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            ConversationId = evt.ConversationId,
            EventType = EventRoutingKeys.ConversationCreated,
            Summary = $"Khách hàng {evt.CustomerName} tạo phiên hỗ trợ: \"{evt.Subject}\"",
            OccurredAt = evt.OccurredAt,
            ProcessedAt = DateTimeOffset.UtcNow
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("HistoryWorker processed {EventType} for conversation {ConversationId}",
            EventRoutingKeys.ConversationCreated, evt.ConversationId);
    }

    public async Task HandleJoinedAsync(ConversationJoinedEvent evt, CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken)) return;

        var history = await EnsureHistoryAsync(evt.ConversationId, evt.OccurredAt, cancellationToken);
        history.AgentName = evt.AgentName;
        if (history.Status == ConversationStatus.Waiting)
        {
            history.Status = ConversationStatus.Active;
        }
        history.LastUpdatedAt = DateTimeOffset.UtcNow;

        dbContext.ConversationAuditEvents.Add(new ConversationAuditEvent
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            ConversationId = evt.ConversationId,
            EventType = EventRoutingKeys.ConversationJoined,
            Summary = $"Nhân viên tư vấn {evt.AgentName} đã tham gia phiên hỗ trợ",
            OccurredAt = evt.OccurredAt,
            ProcessedAt = DateTimeOffset.UtcNow
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("HistoryWorker processed {EventType} for conversation {ConversationId}",
            EventRoutingKeys.ConversationJoined, evt.ConversationId);
    }

    public async Task HandleMessageSentAsync(MessageSentEvent evt, CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken)) return;

        var history = await EnsureHistoryAsync(evt.ConversationId, evt.OccurredAt, cancellationToken);
        history.TotalMessages += 1;

        if (evt.SenderRole == ParticipantRole.Customer)
        {
            history.CustomerMessages += 1;
        }
        else if (evt.SenderRole == ParticipantRole.Agent)
        {
            history.AgentMessages += 1;
            history.AgentName ??= evt.SenderName;
            if (history.Status == ConversationStatus.Waiting)
            {
                history.Status = ConversationStatus.Active;
            }

            if (history.FirstAgentMessageAt is null)
            {
                history.FirstAgentMessageAt = evt.OccurredAt;
                history.FirstResponseSeconds = Math.Max(0, Math.Round((evt.OccurredAt - history.CreatedAt).TotalSeconds, 1));
            }
        }

        history.LastMessagePreview = evt.Content.Length <= 180 ? evt.Content : evt.Content[..177] + "...";
        history.LastUpdatedAt = DateTimeOffset.UtcNow;

        dbContext.ConversationAuditEvents.Add(new ConversationAuditEvent
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            ConversationId = evt.ConversationId,
            EventType = EventRoutingKeys.MessageSent,
            Summary = $"[{evt.SenderRole}] {evt.SenderName}: {Truncate(evt.Content, 120)}",
            OccurredAt = evt.OccurredAt,
            ProcessedAt = DateTimeOffset.UtcNow
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("HistoryWorker processed {EventType} for conversation {ConversationId} (total={Total})",
            EventRoutingKeys.MessageSent, evt.ConversationId, history.TotalMessages);
    }

    public async Task HandleClosedAsync(ConversationClosedEvent evt, CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(evt.EventId, cancellationToken)) return;

        var history = await EnsureHistoryAsync(evt.ConversationId, evt.OccurredAt, cancellationToken);
        history.Status = ConversationStatus.Closed;
        history.ClosedAt = evt.OccurredAt;
        history.DurationSeconds = Math.Max(0, Math.Round((evt.OccurredAt - history.CreatedAt).TotalSeconds, 1));
        history.LastUpdatedAt = DateTimeOffset.UtcNow;

        var noteText = string.IsNullOrWhiteSpace(evt.ResolutionNote)
            ? string.Empty
            : $" (Ghi chú: {Truncate(evt.ResolutionNote, 150)})";

        dbContext.ConversationAuditEvents.Add(new ConversationAuditEvent
        {
            Id = Guid.NewGuid(),
            EventId = evt.EventId,
            ConversationId = evt.ConversationId,
            EventType = EventRoutingKeys.ConversationClosed,
            Summary = $"Phiên hỗ trợ đã đóng bởi {evt.ClosedBy}{noteText}",
            OccurredAt = evt.OccurredAt,
            ProcessedAt = DateTimeOffset.UtcNow
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("HistoryWorker processed {EventType} for conversation {ConversationId} (duration={Duration}s)",
            EventRoutingKeys.ConversationClosed, evt.ConversationId, history.DurationSeconds);
    }

    private async Task<bool> IsAlreadyProcessedAsync(Guid eventId, CancellationToken cancellationToken) =>
        await dbContext.ConversationAuditEvents.AnyAsync(e => e.EventId == eventId, cancellationToken);

    private async Task<ConversationHistory> EnsureHistoryAsync(
        Guid conversationId,
        DateTimeOffset fallbackCreatedAt,
        CancellationToken cancellationToken)
    {
        var history = await dbContext.ConversationHistories
            .FirstOrDefaultAsync(h => h.ConversationId == conversationId, cancellationToken);

        if (history is not null) return history;

        var conv = await dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Participants)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        var customer = conv?.Participants.FirstOrDefault(p => p.Role == ParticipantRole.Customer);
        var agent = conv?.Participants.FirstOrDefault(p => p.Role == ParticipantRole.Agent);

        history = new ConversationHistory
        {
            ConversationId = conversationId,
            Subject = conv?.Subject ?? "Phiên hỗ trợ",
            CustomerName = customer?.DisplayName ?? "Khách hàng",
            AgentName = agent?.DisplayName,
            Status = conv?.Status ?? ConversationStatus.Waiting,
            CreatedAt = conv?.CreatedAt ?? fallbackCreatedAt,
            LastUpdatedAt = DateTimeOffset.UtcNow
        };
        dbContext.ConversationHistories.Add(history);
        return history;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 3), "...");
}
