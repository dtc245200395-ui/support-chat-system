using Microsoft.AspNetCore.SignalR;
using SupportChat.Api.Models;
using SupportChat.Api.Services;

namespace SupportChat.Api.Hubs;

public sealed class ChatHub(
    IChatService chatService,
    ILogger<ChatHub> logger
) : Hub
{
    public const string AgentsLobbyGroup = "agents-lobby";

    public static string GetConversationGroupName(Guid conversationId) => $"conversation-{conversationId}";

    public async Task JoinAgentsLobby(string agentId, string agentName)
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, AgentsLobbyGroup);
        logger.LogInformation("Agent {AgentName} ({AgentId}) joined agents lobby on connection {ConnectionId}",
            agentName, agentId, Context.ConnectionId);
    }

    public async Task LeaveAgentsLobby()
    {
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, AgentsLobbyGroup);
    }

    public async Task JoinConversationGroup(Guid conversationId, string userId, string displayName, string role)
    {
        var groupName = GetConversationGroupName(conversationId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);

        logger.LogInformation(
            "Connection {ConnectionId} ({Role}: {DisplayName}/{UserId}) joined SignalR group {GroupName}",
            Context.ConnectionId, role, displayName, userId, groupName);

        await Clients.Group(groupName).SendAsync("ParticipantJoinedGroup", new
        {
            ConversationId = conversationId,
            UserId = userId,
            DisplayName = displayName,
            Role = role,
            Timestamp = DateTime.UtcNow
        });
    }

    public async Task LeaveConversationGroup(Guid conversationId, string displayName)
    {
        var groupName = GetConversationGroupName(conversationId);
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);

        await Clients.Group(groupName).SendAsync("ParticipantLeftGroup", new
        {
            ConversationId = conversationId,
            DisplayName = displayName,
            Timestamp = DateTime.UtcNow
        });
    }

    public async Task<ConversationDetailDto> JoinConversationAsAgent(Guid conversationId, string agentId, string agentName)
    {
        var result = await chatService.JoinConversationAsync(
            conversationId,
            new JoinConversationRequest(agentId, agentName));

        if (!result.IsSuccess || result.Data is null)
        {
            throw new HubException(result.ErrorMessage ?? "Không thể tham gia phiên hỗ trợ.");
        }

        var groupName = GetConversationGroupName(conversationId);
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);

        await Clients.Group(groupName).SendAsync("AgentJoined", result.Data);
        await Clients.Group(AgentsLobbyGroup).SendAsync("ConversationUpdated", result.Data);

        return result.Data;
    }

    public async Task<RealtimeMessageDto> SendMessage(
        Guid conversationId,
        string senderId,
        string senderName,
        string senderRole,
        string content)
    {
        var result = await chatService.DispatchRealtimeMessageAsync(
            new SendMessagePayload(conversationId, senderId, senderName, senderRole, content));

        if (!result.IsSuccess || result.Data is null)
        {
            throw new HubException(result.ErrorMessage ?? "Không thể gửi tin nhắn.");
        }

        var groupName = GetConversationGroupName(conversationId);
        await Clients.Group(groupName).SendAsync("ReceiveMessage", result.Data);

        return result.Data;
    }

    public async Task SendTyping(Guid conversationId, string displayName, string role)
    {
        var groupName = GetConversationGroupName(conversationId);
        await Clients.OthersInGroup(groupName).SendAsync("UserTyping", new
        {
            ConversationId = conversationId,
            DisplayName = displayName,
            Role = role,
            Timestamp = DateTime.UtcNow
        });
    }

    public async Task<ConversationDetailDto> CloseConversation(
        Guid conversationId,
        string closedBy,
        string closedByRole,
        string? reason = null)
    {
        var result = await chatService.CloseConversationAsync(
            conversationId,
            new CloseConversationRequest(closedBy, closedByRole, reason));

        if (!result.IsSuccess || result.Data is null)
        {
            throw new HubException(result.ErrorMessage ?? "Không thể đóng phiên hỗ trợ.");
        }

        var groupName = GetConversationGroupName(conversationId);
        await Clients.Group(groupName).SendAsync("ConversationClosed", result.Data);
        await Clients.Group(AgentsLobbyGroup).SendAsync("ConversationUpdated", result.Data);

        return result.Data;
    }
}
