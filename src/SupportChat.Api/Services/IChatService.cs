using SupportChat.Contracts.Dtos;
using SupportChat.Contracts.Enums;

namespace SupportChat.Api.Services;

public interface IChatService
{
    Task<ConversationDetailDto> CreateConversationAsync(CreateConversationRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ConversationSummaryDto>> GetConversationsAsync(ConversationStatus? status = null, string? search = null, CancellationToken cancellationToken = default);
    Task<ConversationDetailDto?> GetConversationByIdAsync(Guid conversationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MessageDto>?> GetMessagesAsync(Guid conversationId, CancellationToken cancellationToken = default);
    Task<ConversationHistoryDto?> GetHistoryAsync(Guid conversationId, CancellationToken cancellationToken = default);
    Task<ConversationDetailDto> JoinConversationAsync(Guid conversationId, JoinConversationRequest request, CancellationToken cancellationToken = default);
    Task<MessageDto> SendMessageAsync(Guid conversationId, SendMessageRequest request, CancellationToken cancellationToken = default);
    Task<ConversationDetailDto> CloseConversationAsync(Guid conversationId, CloseConversationRequest? request, CancellationToken cancellationToken = default);
    Task<bool> DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default);
    Task<MessageDto?> AddBotMessageAsync(Guid conversationId, string botName, string content, CancellationToken cancellationToken = default);
}
