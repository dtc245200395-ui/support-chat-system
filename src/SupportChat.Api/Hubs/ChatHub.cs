using Microsoft.AspNetCore.SignalR;
using SupportChat.Api.Services;
using SupportChat.Contracts.Dtos;
using SupportChat.Contracts.Enums;

namespace SupportChat.Api.Hubs;

public sealed class ChatHub(IChatService chatService, IAutoReplyService autoReply, ILogger<ChatHub> logger) : Hub
{
    public const string AgentsLobbyGroup = "agents-lobby";

    public static string GetConversationGroup(Guid conversationId) => $"conversation:{conversationId:D}";

    public async Task JoinConversationGroup(Guid conversationId)
    {
        var groupName = GetConversationGroup(conversationId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        logger.LogDebug("Connection {ConnectionId} joined group {Group}", Context.ConnectionId, groupName);
    }

    public async Task LeaveConversationGroup(Guid conversationId)
    {
        var groupName = GetConversationGroup(conversationId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        logger.LogDebug("Connection {ConnectionId} left group {Group}", Context.ConnectionId, groupName);
    }

    public async Task JoinAgentsLobby()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, AgentsLobbyGroup);
        logger.LogDebug("Connection {ConnectionId} joined agents lobby", Context.ConnectionId);
    }

    public async Task<MessageDto> SendMessage(
        Guid conversationId,
        string senderId,
        string senderName,
        string senderRole,
        string content)
    {
        if (!Enum.TryParse<ParticipantRole>(senderRole, ignoreCase: true, out var parsedRole))
        {
            parsedRole = ParticipantRole.Customer;
        }

        var message = await chatService.SendMessageAsync(
            conversationId,
            new SendMessageRequest(senderId, senderName, parsedRole, content));

        await Clients.Group(GetConversationGroup(conversationId))
            .SendAsync("ReceiveMessage", message);

        await Clients.Group(AgentsLobbyGroup)
            .SendAsync("ConversationActivity", new
            {
                conversationId,
                lastMessagePreview = message.Content.Length > 100 ? message.Content[..97] + "..." : message.Content,
                sentAt = message.SentAt,
                senderName = message.SenderName,
                senderRole = message.SenderRole.ToString()
            });

        if (parsedRole == ParticipantRole.Customer)
        {
            autoReply.Queue(conversationId, content);
        }

        return message;
    }

    public async Task SendTyping(Guid conversationId, string senderName, string senderRole, bool isTyping)
    {
        await Clients.OthersInGroup(GetConversationGroup(conversationId))
            .SendAsync("UserTyping", new
            {
                conversationId,
                senderName,
                senderRole,
                isTyping
            });
    }
}
