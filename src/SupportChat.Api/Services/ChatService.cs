using Microsoft.EntityFrameworkCore;
using SupportChat.Api.Models;
using SupportChat.Contracts;
using SupportChat.Contracts.Events;
using SupportChat.Data;
using SupportChat.Data.Entities;
using SupportChat.Data.Enums;

namespace SupportChat.Api.Services;

public sealed class ChatService(
    SupportChatDbContext dbContext,
    IRabbitMqPublisher publisher,
    ILogger<ChatService> logger
) : IChatService
{
    public async Task<ServiceResult<ConversationDetailDto>> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerId) || string.IsNullOrWhiteSpace(request.CustomerName))
        {
            return ServiceResult<ConversationDetailDto>.Fail(400, "CustomerId và CustomerName là bắt buộc.");
        }

        var now = DateTime.UtcNow;
        var title = string.IsNullOrWhiteSpace(request.Title)
            ? $"Hỗ trợ khách hàng {request.CustomerName.Trim()}"
            : request.Title.Trim();

        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            Title = title,
            CustomerId = request.CustomerId.Trim(),
            CustomerName = request.CustomerName.Trim(),
            Status = ConversationStatus.Waiting,
            CreatedAt = now,
            ConcurrencyStamp = Guid.NewGuid()
        };

        conversation.Participants.Add(new Participant
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            UserId = conversation.CustomerId,
            DisplayName = conversation.CustomerName,
            Role = ParticipantRole.Customer,
            JoinedAt = now
        });

        dbContext.Conversations.Add(conversation);
        await dbContext.SaveChangesAsync(cancellationToken);

        var createdEvent = new ConversationCreatedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversation.Id,
            Title: conversation.Title,
            CustomerId: conversation.CustomerId,
            CustomerName: conversation.CustomerName,
            CreatedAt: now);

        await SafePublishAsync(RabbitMqConstants.RoutingKeyConversationCreated, createdEvent, cancellationToken);

        return ServiceResult<ConversationDetailDto>.Ok(MapToDetailDto(conversation), 201);
    }

    public async Task<ServiceResult<ConversationDetailDto>> JoinConversationAsync(
        Guid conversationId,
        JoinConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.AgentId) || string.IsNullOrWhiteSpace(request.AgentName))
        {
            return ServiceResult<ConversationDetailDto>.Fail(400, "AgentId và AgentName là bắt buộc.");
        }

        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .Include(c => c.History)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationDetailDto>.Fail(404, "Không tìm thấy phiên hỗ trợ.");
        }

        if (conversation.Status == ConversationStatus.Closed)
        {
            return ServiceResult<ConversationDetailDto>.Fail(409, "Phiên hỗ trợ đã đóng, không thể tham gia.");
        }

        var agentId = request.AgentId.Trim();
        var agentName = request.AgentName.Trim();

        if (conversation.Status == ConversationStatus.Active)
        {
            if (string.Equals(conversation.AgentId, agentId, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<ConversationDetailDto>.Ok(MapToDetailDto(conversation));
            }

            return ServiceResult<ConversationDetailDto>.Fail(
                409,
                $"Phiên hỗ trợ đã được nhân viên '{conversation.AgentName}' tiếp nhận.");
        }

        var now = DateTime.UtcNow;
        conversation.AgentId = agentId;
        conversation.AgentName = agentName;
        conversation.Status = ConversationStatus.Active;
        conversation.JoinedAt = now;
        conversation.ConcurrencyStamp = Guid.NewGuid();

        dbContext.Participants.Add(new Participant
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            UserId = agentId,
            DisplayName = agentName,
            Role = ParticipantRole.Agent,
            JoinedAt = now
        });

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ServiceResult<ConversationDetailDto>.Fail(
                409,
                "Phiên hỗ trợ vừa được nhân viên khác tiếp nhận. Vui lòng chọn phiên khác.");
        }

        var joinedEvent = new AgentJoinedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversation.Id,
            AgentId: agentId,
            AgentName: agentName,
            JoinedAt: now);

        await SafePublishAsync(RabbitMqConstants.RoutingKeyAgentJoined, joinedEvent, cancellationToken);

        return ServiceResult<ConversationDetailDto>.Ok(MapToDetailDto(conversation));
    }

    public async Task<ServiceResult<RealtimeMessageDto>> DispatchRealtimeMessageAsync(
        SendMessagePayload payload,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(payload.Content))
        {
            return ServiceResult<RealtimeMessageDto>.Fail(400, "Nội dung tin nhắn không được để trống.");
        }

        if (string.IsNullOrWhiteSpace(payload.SenderId) || string.IsNullOrWhiteSpace(payload.SenderName))
        {
            return ServiceResult<RealtimeMessageDto>.Fail(400, "Thông tin người gửi không hợp lệ.");
        }

        var conversation = await dbContext.Conversations
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == payload.ConversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<RealtimeMessageDto>.Fail(404, "Không tìm thấy phiên hỗ trợ.");
        }

        if (conversation.Status == ConversationStatus.Closed)
        {
            return ServiceResult<RealtimeMessageDto>.Fail(409, "Phiên hỗ trợ đã kết thúc, không thể gửi thêm tin nhắn.");
        }

        var now = DateTime.UtcNow;
        var messageId = Guid.NewGuid();
        var normalizedRole = Enum.TryParse<ParticipantRole>(payload.SenderRole, ignoreCase: true, out var role)
            ? role.ToString()
            : ParticipantRole.Customer.ToString();

        var trimmedContent = payload.Content.Trim();

        // Decoupled persistence: Chat Service does NOT write messages directly to PostgreSQL here.
        // Instead, it publishes MessageSentEvent to RabbitMQ so History Worker persists & updates stats asynchronously.
        var messageEvent = new MessageSentEvent(
            EventId: Guid.NewGuid(),
            MessageId: messageId,
            ConversationId: payload.ConversationId,
            SenderId: payload.SenderId.Trim(),
            SenderName: payload.SenderName.Trim(),
            SenderRole: normalizedRole,
            Content: trimmedContent,
            SentAt: now);

        await SafePublishAsync(RabbitMqConstants.RoutingKeyMessageSent, messageEvent, cancellationToken);

        var realtimeDto = new RealtimeMessageDto(
            MessageId: messageId,
            ConversationId: payload.ConversationId,
            SenderId: messageEvent.SenderId,
            SenderName: messageEvent.SenderName,
            SenderRole: messageEvent.SenderRole,
            Content: messageEvent.Content,
            SentAt: now);

        return ServiceResult<RealtimeMessageDto>.Ok(realtimeDto);
    }

    public async Task<ServiceResult<ConversationDetailDto>> CloseConversationAsync(
        Guid conversationId,
        CloseConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .Include(c => c.History)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationDetailDto>.Fail(404, "Không tìm thấy phiên hỗ trợ.");
        }

        if (conversation.Status == ConversationStatus.Closed)
        {
            return ServiceResult<ConversationDetailDto>.Fail(409, "Phiên hỗ trợ đã được đóng trước đó.");
        }

        var now = DateTime.UtcNow;
        conversation.Status = ConversationStatus.Closed;
        conversation.ClosedAt = now;
        conversation.CloseReason = string.IsNullOrWhiteSpace(request.Reason)
            ? "Kết thúc hỗ trợ"
            : request.Reason.Trim();
        conversation.ConcurrencyStamp = Guid.NewGuid();

        foreach (var participant in conversation.Participants.Where(p => p.LeftAt is null))
        {
            participant.LeftAt = now;
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        var closedEvent = new ConversationClosedEvent(
            EventId: Guid.NewGuid(),
            ConversationId: conversation.Id,
            ClosedBy: string.IsNullOrWhiteSpace(request.ClosedBy) ? "System" : request.ClosedBy.Trim(),
            ClosedByRole: string.IsNullOrWhiteSpace(request.ClosedByRole) ? "System" : request.ClosedByRole.Trim(),
            Reason: conversation.CloseReason,
            ClosedAt: now);

        await SafePublishAsync(RabbitMqConstants.RoutingKeyConversationClosed, closedEvent, cancellationToken);

        return ServiceResult<ConversationDetailDto>.Ok(MapToDetailDto(conversation));
    }

    public async Task<IReadOnlyList<ConversationSummaryDto>> GetConversationsAsync(
        ConversationStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.History)
            .AsQueryable();

        if (status.HasValue)
        {
            query = query.Where(c => c.Status == status.Value);
        }

        var conversations = await query
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(cancellationToken);

        return conversations.Select(c => new ConversationSummaryDto(
            Id: c.Id,
            Title: c.Title,
            CustomerId: c.CustomerId,
            CustomerName: c.CustomerName,
            AgentId: c.AgentId,
            AgentName: c.AgentName,
            Status: c.Status,
            CreatedAt: c.CreatedAt,
            JoinedAt: c.JoinedAt,
            ClosedAt: c.ClosedAt,
            CloseReason: c.CloseReason,
            TotalMessages: c.History?.TotalMessages ?? 0,
            LastMessagePreview: c.History?.LastMessagePreview,
            DurationSeconds: c.History?.DurationSeconds ?? (c.ClosedAt.HasValue ? (c.ClosedAt.Value - c.CreatedAt).TotalSeconds : null)
        )).ToList();
    }

    public async Task<ServiceResult<ConversationDetailDto>> GetConversationByIdAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Participants.OrderBy(p => p.JoinedAt))
            .Include(c => c.History)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        if (conversation is null)
        {
            return ServiceResult<ConversationDetailDto>.Fail(404, "Không tìm thấy phiên hỗ trợ.");
        }

        return ServiceResult<ConversationDetailDto>.Ok(MapToDetailDto(conversation));
    }

    public async Task<ServiceResult<IReadOnlyList<MessageDto>>> GetConversationMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var exists = await dbContext.Conversations
            .AsNoTracking()
            .AnyAsync(c => c.Id == conversationId, cancellationToken);

        if (!exists)
        {
            return ServiceResult<IReadOnlyList<MessageDto>>.Fail(404, "Không tìm thấy phiên hỗ trợ.");
        }

        var messages = await dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.SentAt)
            .ThenBy(m => m.PersistedAt)
            .Select(m => new MessageDto(
                m.Id,
                m.ConversationId,
                m.SenderId,
                m.SenderName,
                m.SenderRole,
                m.Content,
                m.SentAt,
                m.PersistedAt))
            .ToListAsync(cancellationToken);

        return ServiceResult<IReadOnlyList<MessageDto>>.Ok(messages);
    }

    private async Task SafePublishAsync<TEvent>(string routingKey, TEvent @event, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        try
        {
            await publisher.PublishAsync(routingKey, @event, cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to publish {EventType} ({EventId}) to RabbitMQ for conversation {ConversationId}",
                @event.EventType, @event.EventId, @event.ConversationId);
        }
    }

    private static ConversationDetailDto MapToDetailDto(Conversation conversation)
    {
        var participants = conversation.Participants
            .OrderBy(p => p.JoinedAt)
            .Select(p => new ParticipantDto(
                p.Id,
                p.UserId,
                p.DisplayName,
                p.Role,
                p.JoinedAt,
                p.LeftAt))
            .ToList();

        ConversationHistoryDto? historyDto = conversation.History is null
            ? null
            : new ConversationHistoryDto(
                conversation.History.TotalMessages,
                conversation.History.CustomerMessageCount,
                conversation.History.AgentMessageCount,
                conversation.History.FirstMessageAt,
                conversation.History.LastMessageAt,
                conversation.History.LastMessagePreview,
                conversation.History.WaitTimeSeconds,
                conversation.History.DurationSeconds,
                conversation.History.ClosedBy,
                conversation.History.CloseReason,
                conversation.History.UpdatedAt);

        return new ConversationDetailDto(
            Id: conversation.Id,
            Title: conversation.Title,
            CustomerId: conversation.CustomerId,
            CustomerName: conversation.CustomerName,
            AgentId: conversation.AgentId,
            AgentName: conversation.AgentName,
            Status: conversation.Status,
            CreatedAt: conversation.CreatedAt,
            JoinedAt: conversation.JoinedAt,
            ClosedAt: conversation.ClosedAt,
            CloseReason: conversation.CloseReason,
            Participants: participants,
            History: historyDto);
    }
}
