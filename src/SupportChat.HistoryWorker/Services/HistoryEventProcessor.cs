using Microsoft.EntityFrameworkCore;
using SupportChat.Contracts.Events;
using SupportChat.Data;
using SupportChat.Data.Entities;
using SupportChat.Data.Enums;

namespace SupportChat.HistoryWorker.Services;

public sealed class HistoryEventProcessor(
    SupportChatDbContext dbContext,
    ILogger<HistoryEventProcessor> logger
) : IHistoryEventProcessor
{
    public async Task<bool> ProcessConversationCreatedAsync(
        ConversationCreatedEvent @event,
        CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(@event.EventId, cancellationToken))
        {
            logger.LogWarning("Skipping duplicate {EventType} ({EventId})", @event.EventType, @event.EventId);
            return false;
        }

        var history = await dbContext.ConversationHistories
            .FirstOrDefaultAsync(h => h.ConversationId == @event.ConversationId, cancellationToken);

        if (history is null)
        {
            dbContext.ConversationHistories.Add(new ConversationHistory
            {
                ConversationId = @event.ConversationId,
                Title = @event.Title,
                CustomerName = @event.CustomerName,
                Status = ConversationStatus.Waiting,
                CreatedAt = @event.CreatedAt,
                UpdatedAt = DateTime.UtcNow
            });
        }

        TrackProcessedEvent(@event);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation("Initialized history record for conversation {ConversationId}", @event.ConversationId);
        return true;
    }

    public async Task<bool> ProcessAgentJoinedAsync(
        AgentJoinedEvent @event,
        CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(@event.EventId, cancellationToken))
        {
            logger.LogWarning("Skipping duplicate {EventType} ({EventId})", @event.EventType, @event.EventId);
            return false;
        }

        var history = await GetOrInitializeHistoryAsync(@event.ConversationId, cancellationToken);
        if (history is null)
        {
            logger.LogWarning("Conversation {ConversationId} not found while processing AgentJoinedEvent", @event.ConversationId);
            return false;
        }

        history.AgentName = @event.AgentName;
        history.JoinedAt = @event.JoinedAt;
        if (history.Status == ConversationStatus.Waiting)
        {
            history.Status = ConversationStatus.Active;
        }

        history.WaitTimeSeconds = Math.Max(0, Math.Round((@event.JoinedAt - history.CreatedAt).TotalSeconds, 2));
        history.UpdatedAt = DateTime.UtcNow;

        TrackProcessedEvent(@event);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Updated history for conversation {ConversationId}: Agent {AgentName} joined (wait: {WaitSeconds}s)",
            @event.ConversationId, @event.AgentName, history.WaitTimeSeconds);
        return true;
    }

    public async Task<bool> ProcessMessageSentAsync(
        MessageSentEvent @event,
        CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(@event.EventId, cancellationToken))
        {
            logger.LogWarning("Skipping duplicate {EventType} ({EventId})", @event.EventType, @event.EventId);
            return false;
        }

        var messageExists = await dbContext.Messages
            .AnyAsync(m => m.Id == @event.MessageId, cancellationToken);

        if (messageExists)
        {
            logger.LogWarning("Message {MessageId} already persisted. Marking EventId {EventId} as processed.",
                @event.MessageId, @event.EventId);
            TrackProcessedEvent(@event);
            await dbContext.SaveChangesAsync(cancellationToken);
            return false;
        }

        var history = await GetOrInitializeHistoryAsync(@event.ConversationId, cancellationToken);
        if (history is null)
        {
            logger.LogWarning("Conversation {ConversationId} not found while processing MessageSentEvent {MessageId}",
                @event.ConversationId, @event.MessageId);
            return false;
        }

        var role = Enum.TryParse<ParticipantRole>(@event.SenderRole, ignoreCase: true, out var parsedRole)
            ? parsedRole
            : ParticipantRole.Customer;

        var now = DateTime.UtcNow;

        dbContext.Messages.Add(new ChatMessage
        {
            Id = @event.MessageId,
            ConversationId = @event.ConversationId,
            SenderId = @event.SenderId,
            SenderName = @event.SenderName,
            SenderRole = role,
            Content = @event.Content,
            SentAt = @event.SentAt,
            PersistedAt = now
        });

        history.TotalMessages += 1;
        if (role == ParticipantRole.Agent)
        {
            history.AgentMessageCount += 1;
        }
        else if (role == ParticipantRole.Customer)
        {
            history.CustomerMessageCount += 1;
        }

        if (history.FirstMessageAt is null || @event.SentAt < history.FirstMessageAt)
        {
            history.FirstMessageAt = @event.SentAt;
        }

        if (history.LastMessageAt is null || @event.SentAt >= history.LastMessageAt)
        {
            history.LastMessageAt = @event.SentAt;
            history.LastMessagePreview = @event.Content.Length > 200
                ? string.Concat(@event.Content.AsSpan(0, 197), "...")
                : @event.Content;
        }

        history.UpdatedAt = now;

        TrackProcessedEvent(@event);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Persisted message {MessageId} for conversation {ConversationId} (total messages: {Total})",
            @event.MessageId, @event.ConversationId, history.TotalMessages);
        return true;
    }

    public async Task<bool> ProcessConversationClosedAsync(
        ConversationClosedEvent @event,
        CancellationToken cancellationToken = default)
    {
        if (await IsAlreadyProcessedAsync(@event.EventId, cancellationToken))
        {
            logger.LogWarning("Skipping duplicate {EventType} ({EventId})", @event.EventType, @event.EventId);
            return false;
        }

        var history = await GetOrInitializeHistoryAsync(@event.ConversationId, cancellationToken);
        if (history is null)
        {
            logger.LogWarning("Conversation {ConversationId} not found while processing ConversationClosedEvent",
                @event.ConversationId);
            return false;
        }

        history.Status = ConversationStatus.Closed;
        history.ClosedAt = @event.ClosedAt;
        history.ClosedBy = $"{@event.ClosedBy} ({@event.ClosedByRole})";
        history.CloseReason = @event.Reason;
        history.DurationSeconds = Math.Max(0, Math.Round((@event.ClosedAt - history.CreatedAt).TotalSeconds, 2));
        history.UpdatedAt = DateTime.UtcNow;

        TrackProcessedEvent(@event);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Finalized conversation history {ConversationId}: ClosedAt={ClosedAt}, Duration={Duration}s, TotalMessages={Total}",
            @event.ConversationId, @event.ClosedAt, history.DurationSeconds, history.TotalMessages);
        return true;
    }

    private Task<bool> IsAlreadyProcessedAsync(Guid eventId, CancellationToken cancellationToken)
    {
        return dbContext.ProcessedEvents.AnyAsync(e => e.EventId == eventId, cancellationToken);
    }

    private void TrackProcessedEvent(IIntegrationEvent @event)
    {
        dbContext.ProcessedEvents.Add(new ProcessedEvent
        {
            EventId = @event.EventId,
            EventType = @event.EventType,
            ConversationId = @event.ConversationId,
            ProcessedAt = DateTime.UtcNow
        });
    }

    private async Task<ConversationHistory?> GetOrInitializeHistoryAsync(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var history = await dbContext.ConversationHistories
            .FirstOrDefaultAsync(h => h.ConversationId == conversationId, cancellationToken);

        if (history is not null)
        {
            return history;
        }

        var conversation = await dbContext.Conversations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return null;
        }

        history = new ConversationHistory
        {
            ConversationId = conversation.Id,
            Title = conversation.Title,
            CustomerName = conversation.CustomerName,
            AgentName = conversation.AgentName,
            Status = conversation.Status,
            CreatedAt = conversation.CreatedAt,
            JoinedAt = conversation.JoinedAt,
            ClosedAt = conversation.ClosedAt,
            CloseReason = conversation.CloseReason,
            UpdatedAt = DateTime.UtcNow
        };

        dbContext.ConversationHistories.Add(history);
        return history;
    }
}
