namespace SupportChat.Contracts;

public static class RabbitMqConstants
{
    public const string EventsExchange = "support_chat.events";
    public const string DeadLetterExchange = "support_chat.dlx";

    public const string HistoryQueue = "support_chat.history.queue";
    public const string DeadLetterQueue = "support_chat.history.dlq";

    public const string RoutingKeyConversationCreated = "chat.conversation.created";
    public const string RoutingKeyAgentJoined = "chat.conversation.agent_joined";
    public const string RoutingKeyMessageSent = "chat.message.sent";
    public const string RoutingKeyConversationClosed = "chat.conversation.closed";
    public const string RoutingKeyAllChatEvents = "chat.#";
}
