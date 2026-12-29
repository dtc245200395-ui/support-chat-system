using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SupportChat.Contracts.Enums;
using SupportChat.Infrastructure.Persistence;
using SupportChat.Infrastructure.Runtime;

namespace SupportChat.Api.Controllers;

[ApiController]
public sealed class SystemController(
    SupportChatDbContext dbContext,
    RuntimeInfrastructureState runtimeState) : ControllerBase
{
    [HttpGet("/health")]
    public IActionResult Health() => Ok(new
    {
        status = "Healthy",
        service = "SupportChat.Api",
        timestamp = DateTimeOffset.UtcNow
    });

    [HttpGet("/api/system/status")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        var waitingCount = await dbContext.Conversations.CountAsync(c => c.Status == ConversationStatus.Waiting, cancellationToken);
        var activeCount = await dbContext.Conversations.CountAsync(c => c.Status == ConversationStatus.Active, cancellationToken);
        var closedCount = await dbContext.Conversations.CountAsync(c => c.Status == ConversationStatus.Closed, cancellationToken);
        var totalMessages = await dbContext.Messages.CountAsync(cancellationToken);
        var processedEvents = await dbContext.ConversationAuditEvents.CountAsync(cancellationToken);
        var pendingQueueEvents = await dbContext.PendingEvents.CountAsync(e => e.ProcessedAt == null, cancellationToken);

        return Ok(new
        {
            database = new
            {
                provider = runtimeState.DatabaseProvider,
                target = runtimeState.DatabaseTarget,
                usingSqliteFallback = runtimeState.UsingSqliteFallback
            },
            messaging = new
            {
                mode = runtimeState.BrokerMode,
                target = runtimeState.BrokerTarget,
                usingDatabaseQueueFallback = runtimeState.UsingDatabaseQueueFallback,
                lastError = runtimeState.LastBrokerError
            },
            metrics = new
            {
                waitingCount,
                activeCount,
                closedCount,
                totalMessages,
                processedEvents,
                pendingQueueEvents
            },
            timestamp = DateTimeOffset.UtcNow
        });
    }
}
