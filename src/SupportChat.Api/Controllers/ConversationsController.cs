using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using SupportChat.Api.Hubs;
using SupportChat.Api.Services;
using SupportChat.Contracts.Dtos;
using SupportChat.Contracts.Enums;

namespace SupportChat.Api.Controllers;

[ApiController]
[Route("conversations")]
public sealed class ConversationsController(
    IChatService chatService,
    IAutoReplyService autoReply,
    IHubContext<ChatHub> hubContext) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ConversationDetailDto>> Create(
        [FromBody] CreateConversationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var created = await chatService.CreateConversationAsync(request, cancellationToken);

            await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
                .SendAsync("ConversationCreated", created, cancellationToken);

            if (!string.IsNullOrWhiteSpace(request.InitialMessage))
            {
                autoReply.Queue(created.Id, request.InitialMessage);
            }

            return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<ConversationSummaryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ConversationSummaryDto>>> GetAll(
        [FromQuery] ConversationStatus? status,
        [FromQuery] string? search,
        CancellationToken cancellationToken)
    {
        var list = await chatService.GetConversationsAsync(status, search, cancellationToken);
        return Ok(list);
    }

    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationDetailDto>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var detail = await chatService.GetConversationByIdAsync(id, cancellationToken);
        return detail is null ? NotFound(new { error = "Không tìm thấy phiên hỗ trợ." }) : Ok(detail);
    }

    [HttpGet("{id:guid}/messages")]
    [ProducesResponseType(typeof(IReadOnlyList<MessageDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<MessageDto>>> GetMessages(
        Guid id,
        CancellationToken cancellationToken)
    {
        var messages = await chatService.GetMessagesAsync(id, cancellationToken);
        return messages is null ? NotFound(new { error = "Không tìm thấy phiên hỗ trợ." }) : Ok(messages);
    }

    [HttpGet("{id:guid}/history")]
    [ProducesResponseType(typeof(ConversationHistoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConversationHistoryDto>> GetHistory(
        Guid id,
        CancellationToken cancellationToken)
    {
        var history = await chatService.GetHistoryAsync(id, cancellationToken);
        return history is null
            ? NotFound(new { error = "Lịch sử hội thoại chưa được History Worker cập nhật hoặc phiên không tồn tại." })
            : Ok(history);
    }

    [HttpPost("{id:guid}/join")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConversationDetailDto>> Join(
        Guid id,
        [FromBody] JoinConversationRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var detail = await chatService.JoinConversationAsync(id, request, cancellationToken);

            await hubContext.Clients.Group(ChatHub.GetConversationGroup(id))
                .SendAsync("ConversationJoined", detail, cancellationToken);

            await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
                .SendAsync("ConversationUpdated", detail, cancellationToken);

            return Ok(detail);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpPost("{id:guid}/messages")]
    [ProducesResponseType(typeof(MessageDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<MessageDto>> SendMessage(
        Guid id,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var message = await chatService.SendMessageAsync(id, request, cancellationToken);

            await hubContext.Clients.Group(ChatHub.GetConversationGroup(id))
                .SendAsync("ReceiveMessage", message, cancellationToken);

            await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
                .SendAsync("ConversationActivity", new
                {
                    conversationId = id,
                    lastMessagePreview = message.Content.Length > 100 ? message.Content[..97] + "..." : message.Content,
                    sentAt = message.SentAt,
                    senderName = message.SenderName,
                    senderRole = message.SenderRole.ToString()
                }, cancellationToken);

            if (request.SenderRole == ParticipantRole.Customer)
            {
                autoReply.Queue(id, request.Content);
            }

            return Created($"/conversations/{id}/messages", message);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return BadRequest(new { error = ex.Message });
        }
    }

    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        var deleted = await chatService.DeleteConversationAsync(id, cancellationToken);
        if (!deleted) return NotFound(new { error = "Không tìm thấy phiên hỗ trợ." });

        await hubContext.Clients.Group(ChatHub.GetConversationGroup(id))
            .SendAsync("ConversationDeleted", new { id }, cancellationToken);
        await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
            .SendAsync("ConversationDeleted", new { id }, cancellationToken);

        return NoContent();
    }

    [HttpPost("{id:guid}/close")]
    [ProducesResponseType(typeof(ConversationDetailDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ConversationDetailDto>> Close(
        Guid id,
        [FromBody] CloseConversationRequest? request,
        CancellationToken cancellationToken)
    {
        try
        {
            var closed = await chatService.CloseConversationAsync(id, request, cancellationToken);

            await hubContext.Clients.Group(ChatHub.GetConversationGroup(id))
                .SendAsync("ConversationClosed", closed, cancellationToken);

            await hubContext.Clients.Group(ChatHub.AgentsLobbyGroup)
                .SendAsync("ConversationUpdated", closed, cancellationToken);

            return Ok(closed);
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { error = ex.Message });
        }
    }
}
