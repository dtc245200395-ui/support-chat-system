using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SupportChat.Contracts.Enums;
using SupportChat.Contracts.Events;
using SupportChat.HistoryWorker.Services;
using SupportChat.Infrastructure.Entities;
using SupportChat.Infrastructure.Persistence;
using Xunit;

namespace SupportChat.Tests;

public sealed class HistoryEventProcessorTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static SupportChatDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SupportChatDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new SupportChatDbContext(options);
    }

    [Fact]
    public async Task HistoryWorker_ProcessesEventsIdempotently_AndCalculatesMetrics()
    {
        await using var db = CreateDbContext();
        var convId = Guid.NewGuid();
        var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);

        db.Conversations.Add(new Conversation
        {
            Id = convId,
            Subject = "Hỗ trợ hóa đơn",
            Status = ConversationStatus.Waiting,
            CreatedAt = t0
        });
        await db.SaveChangesAsync();

        var processor = new HistoryEventProcessor(db, NullLogger<HistoryEventProcessor>.Instance);

        var createdEvent = new ConversationCreatedEvent(Guid.NewGuid(), convId, "Hỗ trợ hóa đơn", "cust-1", "Trần Bình", t0);
        await processor.ProcessRawEventAsync(EventRoutingKeys.ConversationCreated, JsonSerializer.Serialize(createdEvent, JsonOptions));
        // Duplicate delivery must be ignored idempotently
        await processor.ProcessRawEventAsync(EventRoutingKeys.ConversationCreated, JsonSerializer.Serialize(createdEvent, JsonOptions));

        var custMsg = new MessageSentEvent(Guid.NewGuid(), Guid.NewGuid(), convId, "cust-1", "Trần Bình", ParticipantRole.Customer, "Xin cấp lại hóa đơn", t0.AddSeconds(5));
        await processor.ProcessRawEventAsync(EventRoutingKeys.MessageSent, JsonSerializer.Serialize(custMsg, JsonOptions));

        var joined = new ConversationJoinedEvent(Guid.NewGuid(), convId, "agent-1", "Minh Anh", t0.AddSeconds(15));
        await processor.ProcessRawEventAsync(EventRoutingKeys.ConversationJoined, JsonSerializer.Serialize(joined, JsonOptions));

        var agentMsg = new MessageSentEvent(Guid.NewGuid(), Guid.NewGuid(), convId, "agent-1", "Minh Anh", ParticipantRole.Agent, "Em gửi lại hóa đơn ngay ạ", t0.AddSeconds(30));
        await processor.ProcessRawEventAsync(EventRoutingKeys.MessageSent, JsonSerializer.Serialize(agentMsg, JsonOptions));

        var closed = new ConversationClosedEvent(Guid.NewGuid(), convId, "Minh Anh", "Đã gửi hóa đơn", t0.AddSeconds(90));
        await processor.ProcessRawEventAsync(EventRoutingKeys.ConversationClosed, JsonSerializer.Serialize(closed, JsonOptions));

        var history = await db.ConversationHistories
            .Include(h => h.AuditEvents)
            .FirstAsync(h => h.ConversationId == convId);

        Assert.Equal(ConversationStatus.Closed, history.Status);
        Assert.Equal(2, history.TotalMessages);
        Assert.Equal(1, history.CustomerMessages);
        Assert.Equal(1, history.AgentMessages);
        Assert.Equal(30.0, history.FirstResponseSeconds);
        Assert.Equal(90.0, history.DurationSeconds);
        Assert.Equal(5, history.AuditEvents.Count);
    }
}
