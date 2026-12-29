using Microsoft.EntityFrameworkCore;
using SupportChat.Contracts.Dtos;
using SupportChat.Contracts.Enums;
using SupportChat.Contracts.Events;
using SupportChat.Infrastructure.Entities;
using SupportChat.Infrastructure.Messaging;
using SupportChat.Infrastructure.Persistence;

namespace SupportChat.Api.Services;

public sealed class ChatService(
    SupportChatDbContext dbContext,
    IChatEventPublisher eventPublisher,
    ILogger<ChatService> logger) : IChatService
{
    public async Task<ConversationDetailDto> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.CustomerName))
            throw new ArgumentException("Tên khách hàng không được để trống.", nameof(request));

        if (string.IsNullOrWhiteSpace(request.Subject))
            throw new ArgumentException("Tiêu đề hỗ trợ không được để trống.", nameof(request));

        var now = DateTimeOffset.UtcNow;
        var customerExternalId = string.IsNullOrWhiteSpace(request.CustomerEmail)
            ? $"cust-{Guid.NewGuid():N}"[..13]
            : request.CustomerEmail.Trim();

        var conversation = new Conversation
        {
            Id = Guid.NewGuid(),
            Subject = request.Subject.Trim(),
            Status = ConversationStatus.Waiting,
            CreatedAt = now
        };

        var customerParticipant = new Participant
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            ExternalId = customerExternalId,
            DisplayName = request.CustomerName.Trim(),
            Role = ParticipantRole.Customer,
            JoinedAt = now
        };

        conversation.Participants.Add(customerParticipant);

        ChatMessage? initialMessage = null;
        if (!string.IsNullOrWhiteSpace(request.InitialMessage))
        {
            initialMessage = new ChatMessage
            {
                Id = Guid.NewGuid(),
                ConversationId = conversation.Id,
                SenderId = customerParticipant.ExternalId,
                SenderName = customerParticipant.DisplayName,
                SenderRole = ParticipantRole.Customer,
                Content = request.InitialMessage.Trim(),
                SentAt = now
            };
            conversation.Messages.Add(initialMessage);
        }

        dbContext.Conversations.Add(conversation);
        await dbContext.SaveChangesAsync(cancellationToken);

        await eventPublisher.PublishAsync(
            EventRoutingKeys.ConversationCreated,
            new ConversationCreatedEvent(
                Guid.NewGuid(),
                conversation.Id,
                conversation.Subject,
                customerParticipant.ExternalId,
                customerParticipant.DisplayName,
                now),
            cancellationToken);

        if (initialMessage is not null)
        {
            await eventPublisher.PublishAsync(
                EventRoutingKeys.MessageSent,
                new MessageSentEvent(
                    Guid.NewGuid(),
                    initialMessage.Id,
                    conversation.Id,
                    initialMessage.SenderId,
                    initialMessage.SenderName,
                    initialMessage.SenderRole,
                    initialMessage.Content,
                    initialMessage.SentAt),
                cancellationToken);
        }

        logger.LogInformation("Created conversation {ConversationId} for customer {CustomerName}",
            conversation.Id, customerParticipant.DisplayName);

        return MapDetail(conversation);
    }

    public async Task<IReadOnlyList<ConversationSummaryDto>> GetConversationsAsync(
        ConversationStatus? status = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Participants)
            .Include(c => c.Messages)
            .AsQueryable();

        if (status.HasValue)
        {
            query = query.Where(c => c.Status == status.Value);
        }

        var conversations = await query
            .OrderByDescending(c => c.CreatedAt)
            .ToListAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            conversations = conversations
                .Where(c =>
                    c.Subject.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    c.Participants.Any(p => p.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    c.Id.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return conversations.Select(c =>
        {
            var customer = c.Participants.FirstOrDefault(p => p.Role == ParticipantRole.Customer);
            var agent = c.Participants.FirstOrDefault(p => p.Role == ParticipantRole.Agent);
            var lastMsg = c.Messages.OrderByDescending(m => m.SentAt).FirstOrDefault();

            return new ConversationSummaryDto(
                c.Id,
                c.Subject,
                customer?.DisplayName ?? "Khách hàng",
                agent?.DisplayName,
                c.Status,
                c.CreatedAt,
                c.JoinedAt,
                c.ClosedAt,
                c.Messages.Count,
                lastMsg is null ? null : Truncate(lastMsg.Content, 100));
        }).ToList();
    }

    public async Task<ConversationDetailDto?> GetConversationByIdAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await dbContext.Conversations
            .AsNoTracking()
            .Include(c => c.Participants)
            .Include(c => c.Messages)
            .Include(c => c.History)
                .ThenInclude(h => h!.AuditEvents)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        return conversation is null ? null : MapDetail(conversation);
    }

    public async Task<IReadOnlyList<MessageDto>?> GetMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var exists = await dbContext.Conversations
            .AsNoTracking()
            .AnyAsync(c => c.Id == conversationId, cancellationToken);

        if (!exists) return null;

        var messages = await dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId)
            .OrderBy(m => m.SentAt)
            .ToListAsync(cancellationToken);

        return messages.Select(MapMessage).ToList();
    }

    public async Task<ConversationHistoryDto?> GetHistoryAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var history = await dbContext.ConversationHistories
            .AsNoTracking()
            .Include(h => h.AuditEvents)
            .FirstOrDefaultAsync(h => h.ConversationId == conversationId, cancellationToken);

        return history is null ? null : MapHistory(history);
    }

    public async Task<ConversationDetailDto> JoinConversationAsync(
        Guid conversationId,
        JoinConversationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.AgentName))
            throw new ArgumentException("Tên nhân viên tư vấn không được để trống.", nameof(request));

        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .Include(c => c.Messages)
            .Include(c => c.History)
                .ThenInclude(h => h!.AuditEvents)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy phiên hỗ trợ {conversationId}.");

        if (conversation.Status == ConversationStatus.Closed)
            throw new InvalidOperationException("Phiên hỗ trợ đã đóng, không thể tham gia.");

        var now = DateTimeOffset.UtcNow;
        var agentExternalId = string.IsNullOrWhiteSpace(request.AgentId)
            ? $"agent-{Guid.NewGuid():N}"[..14]
            : request.AgentId.Trim();

        var existingAgent = conversation.Participants.FirstOrDefault(
            p => p.Role == ParticipantRole.Agent &&
                 string.Equals(p.DisplayName, request.AgentName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (existingAgent is null)
        {
            var agent = new Participant
            {
                Id = Guid.NewGuid(),
                ConversationId = conversation.Id,
                ExternalId = agentExternalId,
                DisplayName = request.AgentName.Trim(),
                Role = ParticipantRole.Agent,
                JoinedAt = now
            };
            conversation.Participants.Add(agent);
            dbContext.Participants.Add(agent);
        }

        var statusChanged = conversation.Status == ConversationStatus.Waiting;
        if (statusChanged)
        {
            conversation.Status = ConversationStatus.Active;
            conversation.JoinedAt ??= now;
        }

        var systemMsg = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderId = "system",
            SenderName = "Hệ thống",
            SenderRole = ParticipantRole.System,
            Content = $"Nhân viên tư vấn {request.AgentName.Trim()} đã tham gia phiên hỗ trợ.",
            SentAt = now
        };
        conversation.Messages.Add(systemMsg);
        dbContext.Messages.Add(systemMsg);

        await dbContext.SaveChangesAsync(cancellationToken);

        await eventPublisher.PublishAsync(
            EventRoutingKeys.ConversationJoined,
            new ConversationJoinedEvent(
                Guid.NewGuid(),
                conversation.Id,
                agentExternalId,
                request.AgentName.Trim(),
                now),
            cancellationToken);

        logger.LogInformation("Agent {AgentName} joined conversation {ConversationId} (status={Status})",
            request.AgentName, conversation.Id, conversation.Status);

        return MapDetail(conversation);
    }

    public async Task<MessageDto> SendMessageAsync(
        Guid conversationId,
        SendMessageRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Content))
            throw new ArgumentException("Nội dung tin nhắn không được để trống.", nameof(request));

        if (string.IsNullOrWhiteSpace(request.SenderName))
            throw new ArgumentException("Tên người gửi không được để trống.", nameof(request));

        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy phiên hỗ trợ {conversationId}.");

        if (conversation.Status == ConversationStatus.Closed)
            throw new InvalidOperationException("Phiên hỗ trợ đã đóng, không thể gửi thêm tin nhắn.");

        var now = DateTimeOffset.UtcNow;
        var senderId = string.IsNullOrWhiteSpace(request.SenderId)
            ? $"{request.SenderRole.ToString().ToLowerInvariant()}-{Guid.NewGuid():N}"[..14]
            : request.SenderId.Trim();

        // If an agent sends a message while conversation is Waiting, auto-transition to Active
        if (request.SenderRole == ParticipantRole.Agent && conversation.Status == ConversationStatus.Waiting)
        {
            conversation.Status = ConversationStatus.Active;
            conversation.JoinedAt ??= now;

            if (!conversation.Participants.Any(p => p.Role == ParticipantRole.Agent))
            {
                dbContext.Participants.Add(new Participant
                {
                    Id = Guid.NewGuid(),
                    ConversationId = conversation.Id,
                    ExternalId = senderId,
                    DisplayName = request.SenderName.Trim(),
                    Role = ParticipantRole.Agent,
                    JoinedAt = now
                });
            }
        }

        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderId = senderId,
            SenderName = request.SenderName.Trim(),
            SenderRole = request.SenderRole,
            Content = request.Content.Trim(),
            SentAt = now
        };

        dbContext.Messages.Add(message);
        await dbContext.SaveChangesAsync(cancellationToken);

        await eventPublisher.PublishAsync(
            EventRoutingKeys.MessageSent,
            new MessageSentEvent(
                Guid.NewGuid(),
                message.Id,
                conversation.Id,
                message.SenderId,
                message.SenderName,
                message.SenderRole,
                message.Content,
                message.SentAt),
            cancellationToken);

        return MapMessage(message);
    }

    public async Task<ConversationDetailDto> CloseConversationAsync(
        Guid conversationId,
        CloseConversationRequest? request,
        CancellationToken cancellationToken = default)
    {
        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .Include(c => c.Messages)
            .Include(c => c.History)
                .ThenInclude(h => h!.AuditEvents)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            ?? throw new KeyNotFoundException($"Không tìm thấy phiên hỗ trợ {conversationId}.");

        if (conversation.Status == ConversationStatus.Closed)
        {
            return MapDetail(conversation);
        }

        var now = DateTimeOffset.UtcNow;
        var closedBy = string.IsNullOrWhiteSpace(request?.ClosedBy) ? "System" : request!.ClosedBy!.Trim();

        conversation.Status = ConversationStatus.Closed;
        conversation.ClosedAt = now;
        conversation.ClosedBy = closedBy;
        conversation.ResolutionNote = string.IsNullOrWhiteSpace(request?.ResolutionNote)
            ? null
            : request!.ResolutionNote!.Trim();

        var systemMsg = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversation.Id,
            SenderId = "system",
            SenderName = "Hệ thống",
            SenderRole = ParticipantRole.System,
            Content = string.IsNullOrWhiteSpace(conversation.ResolutionNote)
                ? $"Phiên hỗ trợ đã được đóng bởi {closedBy}."
                : $"Phiên hỗ trợ đã được đóng bởi {closedBy}. Ghi chú: {conversation.ResolutionNote}",
            SentAt = now
        };
        conversation.Messages.Add(systemMsg);
        dbContext.Messages.Add(systemMsg);

        await dbContext.SaveChangesAsync(cancellationToken);

        await eventPublisher.PublishAsync(
            EventRoutingKeys.ConversationClosed,
            new ConversationClosedEvent(
                Guid.NewGuid(),
                conversation.Id,
                closedBy,
                conversation.ResolutionNote,
                now),
            cancellationToken);

        logger.LogInformation("Closed conversation {ConversationId} by {ClosedBy}", conversation.Id, closedBy);

        return MapDetail(conversation);
    }

    public async Task<MessageDto?> AddBotMessageAsync(
        Guid conversationId,
        string botName,
        string content,
        CancellationToken cancellationToken = default)
    {
        var conversation = await dbContext.Conversations
            .Include(c => c.Participants)
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken);

        // Bot chỉ trả lời khi phiên còn mở và nhân viên không đang trực tiếp chat (không có tin nhân viên trong 2 phút gần nhất)
        if (conversation is null || conversation.Status == ConversationStatus.Closed)
        {
            return null;
        }

        var activeSince = DateTimeOffset.UtcNow.AddMinutes(-2);
        var recentMessages = await dbContext.Messages
            .AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.SenderRole == ParticipantRole.Agent)
            .OrderByDescending(m => m.SentAt)
            .Take(1)
            .ToListAsync(cancellationToken);
        if (recentMessages.Any(m => m.SentAt >= activeSince))
        {
            return null;
        }

        var message = new ChatMessage
        {
            Id = Guid.NewGuid(),
            ConversationId = conversationId,
            SenderId = "ai-bot",
            SenderName = botName,
            SenderRole = ParticipantRole.Bot,
            Content = content,
            SentAt = DateTimeOffset.UtcNow
        };

        dbContext.Messages.Add(message);
        await dbContext.SaveChangesAsync(cancellationToken);

        await eventPublisher.PublishAsync(
            EventRoutingKeys.MessageSent,
            new MessageSentEvent(
                Guid.NewGuid(), message.Id, conversationId, message.SenderId, message.SenderName,
                message.SenderRole, message.Content, message.SentAt),
            cancellationToken);

        return MapMessage(message);
    }

    public async Task<bool> DeleteConversationAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var exists = await dbContext.Conversations.AnyAsync(c => c.Id == conversationId, cancellationToken);
        if (!exists) return false;

        await dbContext.ConversationAuditEvents.Where(e => e.ConversationId == conversationId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.ConversationHistories.Where(h => h.ConversationId == conversationId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.Messages.Where(m => m.ConversationId == conversationId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.Participants.Where(p => p.ConversationId == conversationId).ExecuteDeleteAsync(cancellationToken);
        await dbContext.Conversations.Where(c => c.Id == conversationId).ExecuteDeleteAsync(cancellationToken);

        logger.LogInformation("Deleted conversation {ConversationId}", conversationId);
        return true;
    }

    private static ConversationDetailDto MapDetail(Conversation conversation)
    {
        var participants = conversation.Participants
            .OrderBy(p => p.JoinedAt)
            .Select(p => new ParticipantDto(p.Id, p.ExternalId, p.DisplayName, p.Role, p.JoinedAt))
            .ToList();

        var messages = conversation.Messages
            .OrderBy(m => m.SentAt)
            .Select(MapMessage)
            .ToList();

        return new ConversationDetailDto(
            conversation.Id,
            conversation.Subject,
            conversation.Status,
            conversation.CreatedAt,
            conversation.JoinedAt,
            conversation.ClosedAt,
            conversation.ClosedBy,
            conversation.ResolutionNote,
            participants,
            messages,
            conversation.History is null ? null : MapHistory(conversation.History));
    }

    private static MessageDto MapMessage(ChatMessage m) =>
        new(m.Id, m.ConversationId, m.SenderId, m.SenderName, m.SenderRole, m.Content, m.SentAt);

    private static ConversationHistoryDto MapHistory(ConversationHistory history)
    {
        var audit = history.AuditEvents
            .OrderByDescending(e => e.OccurredAt)
            .Select(e => new AuditEventDto(e.Id, e.EventType, e.Summary, e.OccurredAt, e.ProcessedAt))
            .ToList();

        return new ConversationHistoryDto(
            history.ConversationId,
            history.Status,
            history.TotalMessages,
            history.CustomerMessages,
            history.AgentMessages,
            history.FirstResponseSeconds,
            history.DurationSeconds,
            history.LastUpdatedAt,
            history.LastMessagePreview,
            audit);
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : string.Concat(value.AsSpan(0, maxLength - 3), "...");
}
