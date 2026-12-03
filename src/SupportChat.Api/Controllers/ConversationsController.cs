using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SupportChat.Api.Hubs;
using SupportChat.Api.Models;
using SupportChat.Api.Services;
using SupportChat.Data.Enums;

namespace SupportChat.Api.Controllers;

[ApiController]
[Route("conversations")]
public sealed class ConversationsController(
    IChatService chatService,
    IHubContext<ChatHub> hubContext
) : ControllerBase
{
    /// <summary>
    /// Tạo phiên hỗ trợ mới với trạng thái ban đầu là Waiting.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> CreateConversation(
        [FromBody] CreateConversationRequest request,
        CancellationToken cancellationToken)
    {
        var result = await chatService.CreateConversationAsync(request, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return StatusCode(result.StatusCode, new { error = result.ErrorMessage });
        }

        await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
            .SendAsync("ConversationCreated", result.Data, cancellationToken);

        return CreatedAtAction(nameof(GetConversationById), new { id = result.Data.Id }, result.Data);
    }

    /// <summary>
    /// Lấy danh sách các phiên hỗ trợ (hỗ trợ lọc theo trạng thái: Waiting, Active, Closed).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ConversationSummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetConversations(
        [FromQuery] ConversationStatus? status,
        CancellationToken cancellationToken)
    {
        var conversations = await chatService.GetConversationsAsync(status, cancellationToken);
        return Ok(conversations);
    }

    /// <summary>
    /// Lấy chi tiết một phiên hỗ trợ, danh sách người tham gia và thống kê lịch sử.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetConversationById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await chatService.GetConversationByIdAsync(id, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return StatusCode(result.StatusCode, new { error = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Tra cứu lịch sử tin nhắn của một phiên hỗ trợ (do History Worker lưu bất đồng bộ qua RabbitMQ).
    /// </summary>
    [HttpGet("{id:guid}/messages")]
    [ProducesResponseType(typeof(IReadOnlyList<MessageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetConversationMessages(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await chatService.GetConversationMessagesAsync(id, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return StatusCode(result.StatusCode, new { error = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Cho phép nhân viên tư vấn tham gia phiên hỗ trợ đang ở trạng thái Waiting -> Active.
    /// </summary>
    [HttpPost("{id:guid}/join")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> JoinConversation(
        Guid id,
        [FromBody] JoinConversationRequest request,
        CancellationToken cancellationToken)
    {
        var result = await chatService.JoinConversationAsync(id, request, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return StatusCode(result.StatusCode, new { error = result.ErrorMessage });
        }

        await hubContext.Clients.Group(ChatHub.GetConversationGroupName(id))
            .SendAsync("AgentJoined", result.Data, cancellationToken);
        await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
            .SendAsync("ConversationUpdated", result.Data, cancellationToken);

        return Ok(result.Data);
    }

    /// <summary>
    /// Đóng phiên hỗ trợ (chuyển trạng thái sang Closed) và phát sự kiện kết thúc phiên vào RabbitMQ.
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CloseConversation(
        Guid id,
        [FromBody] CloseConversationRequest? request,
        CancellationToken cancellationToken)
    {
        var effectiveRequest = request ?? new CloseConversationRequest("System", "System", "Đóng qua REST API");
        var result = await chatService.CloseConversationAsync(id, effectiveRequest, cancellationToken);
        if (!result.IsSuccess || result.Data is null)
        {
            return StatusCode(result.StatusCode, new { error = result.ErrorMessage });
        }

        await hubContext.Clients.Group(ChatHub.GetConversationGroupName(id))
            .SendAsync("ConversationClosed", result.Data, cancellationToken);
        await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
            .SendAsync("ConversationUpdated", result.Data, cancellationToken);

        return Ok(result.Data);
    }
}
