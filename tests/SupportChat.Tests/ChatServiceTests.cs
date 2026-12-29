using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SupportChat.Api.Services;
using SupportChat.Contracts.Dtos;
using SupportChat.Contracts.Enums;
using SupportChat.Contracts.Events;
using SupportChat.Infrastructure.Messaging;
using SupportChat.Infrastructure.Persistence;
using Xunit;

namespace SupportChat.Tests;

public sealed class ChatServiceTests
{
    private sealed class RecordingEventPublisher : IChatEventPublisher
    {
        public List<(string RoutingKey, object Payload)> Events { get; } = [];

        public Task PublishAsync<TEvent>(string routingKey, TEvent payload, CancellationToken cancellationToken = default)
            where TEvent : class
        {
            Events.Add((routingKey, payload));
            return Task.CompletedTask;
        }
    }

    private static SupportChatDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<SupportChatDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options;
        return new SupportChatDbContext(options);
    }

    [Fact]
    public async Task FullConversationLifecycle_TransitionsWaitingActiveClosed_AndPublishesEvents()
    {
        await using var db = CreateDbContext();
        var publisher = new RecordingEventPublisher();
        var service = new ChatService(db, publisher, NullLogger<ChatService>.Instance);

        var created = await service.CreateConversationAsync(new CreateConversationRequest(
            "Nguyễn Văn A",
            "a@example.com",
            "Lỗi đăng nhập",
            "Mình không đăng nhập được tài khoản"));

        Assert.Equal(ConversationStatus.Waiting, created.Status);
        Assert.Single(created.Participants);
        Assert.Single(created.Messages);
        Assert.Contains(publisher.Events, e => e.RoutingKey == EventRoutingKeys.ConversationCreated);
        Assert.Contains(publisher.Events, e => e.RoutingKey == EventRoutingKeys.MessageSent);

        var joined = await service.JoinConversationAsync(created.Id, new JoinConversationRequest("TVV Lan", "agent-01"));
        Assert.Equal(ConversationStatus.Active, joined.Status);
        Assert.Equal(2, joined.Participants.Count);
        Assert.NotNull(joined.JoinedAt);
        Assert.Contains(publisher.Events, e => e.RoutingKey == EventRoutingKeys.ConversationJoined);

        var reply = await service.SendMessageAsync(created.Id, new SendMessageRequest(
            "agent-01",
            "TVV Lan",
            ParticipantRole.Agent,
            "Chào anh, em đã kiểm tra tài khoản giúp anh ạ."));

        Assert.Equal(ParticipantRole.Agent, reply.SenderRole);

        var closed = await service.CloseConversationAsync(created.Id, new CloseConversationRequest("TVV Lan", "Đã xử lý xong"));
        Assert.Equal(ConversationStatus.Closed, closed.Status);
        Assert.NotNull(closed.ClosedAt);
        Assert.Equal("Đã xử lý xong", closed.ResolutionNote);
        Assert.Contains(publisher.Events, e => e.RoutingKey == EventRoutingKeys.ConversationClosed);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SendMessageAsync(created.Id, new SendMessageRequest("cust", "Nguyễn Văn A", ParticipantRole.Customer, "Tin nhắn sau khi đóng")));

        var closedList = await service.GetConversationsAsync(ConversationStatus.Closed);
        Assert.Single(closedList);
        Assert.Equal(created.Id, closedList[0].Id);
    }
}
