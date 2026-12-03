using SupportChat.Contracts.Events;

namespace SupportChat.HistoryWorker.Services;

public interface IHistoryEventProcessor
{
    Task<bool> ProcessConversationCreatedAsync(ConversationCreatedEvent @event, CancellationToken cancellationToken = default);
    Task<bool> ProcessAgentJoinedAsync(AgentJoinedEvent @event, CancellationToken cancellationToken = default);
    Task<bool> ProcessMessageSentAsync(MessageSentEvent @event, CancellationToken cancellationToken = default);
    Task<bool> ProcessConversationClosedAsync(ConversationClosedEvent @event, CancellationToken cancellationToken = default);
}
