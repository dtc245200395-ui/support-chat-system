using SupportChat.Api.Models;
using SupportChat.Data.Enums;

namespace SupportChat.Api.Services;

public interface IChatService
{
    Task<ServiceResult<ConversationDetailDto>> CreateConversationAsync(
        CreateConversationRequest request,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<ConversationDetailDto>> JoinConversationAsync(
        Guid conversationId,
        JoinConversationRequest request,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<RealtimeMessageDto>> DispatchRealtimeMessageAsync(
        SendMessagePayload payload,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<ConversationDetailDto>> CloseConversationAsync(
        Guid conversationId,
        CloseConversationRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ConversationSummaryDto>> GetConversationsAsync(
        ConversationStatus? status = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<ConversationDetailDto>> GetConversationByIdAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<IReadOnlyList<MessageDto>>> GetConversationMessagesAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);
}
