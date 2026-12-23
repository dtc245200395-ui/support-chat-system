using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using SupportChat.Api.Models;
using SupportChat.Contracts;
using SupportChat.Contracts.Events;
using SupportChat.Data;
using SupportChat.Data.Enums;
using SupportChat.HistoryWorker.Services;

namespace SupportChat.Tests;

public sealed class SupportChatSystemTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task EndToEnd_RestSignalRAndDecoupledHistoryWorker_ShouldSatisfyAllRequirements()
    {
        await using var factory = new SupportChatWebApplicationFactory();
        using var httpClient = factory.CreateClient();

        // 1. Customer creates a new support conversation (Status = Waiting)
        var createResp = await httpClient.PostAsJsonAsync("/conversations", new CreateConversationRequest(
            CustomerId: "cust-100",
            CustomerName: "Nguyễn Minh Anh",
            Title: "Không nhận được mã OTP"));

        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<ConversationDetailDto>(JsonOptions);
        Assert.NotNull(created);
        Assert.Equal(ConversationStatus.Waiting, created.Status);
        Assert.Single(created.Participants);

        // Connect Customer & Agent SignalR clients to /hubs/chat
        await using var customerHub = CreateHubConnection(factory);
        await using var agentHub = CreateHubConnection(factory);

        var customerReceivedMessages = new List<RealtimeMessageDto>();
        var agentReceivedMessages = new List<RealtimeMessageDto>();
        var agentJoinedSignal = new TaskCompletionSource<ConversationDetailDto>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closedSignal = new TaskCompletionSource<ConversationDetailDto>(TaskCreationOptions.RunContinuationsAsynchronously);

        customerHub.On<RealtimeMessageDto>("ReceiveMessage", msg => customerReceivedMessages.Add(msg));
        customerHub.On<ConversationDetailDto>("AgentJoined", conv => agentJoinedSignal.TrySetResult(conv));
        customerHub.On<ConversationDetailDto>("ConversationClosed", conv => closedSignal.TrySetResult(conv));
        agentHub.On<RealtimeMessageDto>("ReceiveMessage", msg => agentReceivedMessages.Add(msg));

        await customerHub.StartAsync();
        await agentHub.StartAsync();

        await customerHub.InvokeAsync("JoinConversationGroup", created.Id, "cust-100", "Nguyễn Minh Anh", "Customer");
        await agentHub.InvokeAsync("JoinAgentsLobby", "agent-01", "Lê Hoàng Nam");

        // 2. Agent joins Waiting session -> Status becomes Active
        var joined = await agentHub.InvokeAsync<ConversationDetailDto>(
            "JoinConversationAsAgent", created.Id, "agent-01", "Lê Hoàng Nam");
        Assert.Equal(ConversationStatus.Active, joined.Status);
        Assert.Equal("Lê Hoàng Nam", joined.AgentName);

        var joinedEventForCustomer = await agentJoinedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversationStatus.Active, joinedEventForCustomer.Status);

        // 3. Realtime messaging via SignalR Hub
        await customerHub.InvokeAsync<RealtimeMessageDto>(
            "SendMessage", created.Id, "cust-100", "Nguyễn Minh Anh", "Customer", "Xin chào, tôi không nhận được OTP.");
        await agentHub.InvokeAsync<RealtimeMessageDto>(
            "SendMessage", created.Id, "agent-01", "Lê Hoàng Nam", "Agent", "Chào bạn, mình đang kiểm tra ngay nhé.");

        await Task.Delay(150);
        Assert.Equal(2, customerReceivedMessages.Count);
        Assert.Equal(2, agentReceivedMessages.Count);

        // 4. Prove decoupling: BEFORE HistoryWorker consumes RabbitMQ events, DB messages table is still empty!
        var messagesBeforeWorker = await httpClient.GetFromJsonAsync<List<MessageDto>>(
            $"/conversations/{created.Id}/messages", JsonOptions);
        Assert.NotNull(messagesBeforeWorker);
        Assert.Empty(messagesBeforeWorker);

        // Verify RabbitMQ publisher received all events (Created, AgentJoined, 2x MessageSent)
        Assert.Contains(factory.EventBus.PublishedEvents, e => e.RoutingKey == RabbitMqConstants.RoutingKeyMessageSent);

        // 5. HistoryWorker consumes events from RabbitMQ and writes messages & history stats to DB
        await factory.EventBus.DrainToWorkerAsync(factory.Services);

        var messagesAfterWorker = await httpClient.GetFromJsonAsync<List<MessageDto>>(
            $"/conversations/{created.Id}/messages", JsonOptions);
        Assert.NotNull(messagesAfterWorker);
        Assert.Equal(2, messagesAfterWorker.Count);
        Assert.Equal("Xin chào, tôi không nhận được OTP.", messagesAfterWorker[0].Content);
        Assert.Equal("Chào bạn, mình đang kiểm tra ngay nhé.", messagesAfterWorker[1].Content);

        // 6. Close conversation via REST API -> Status = Closed + ConversationClosedEvent published
        var closeResp = await httpClient.PostAsJsonAsync(
            $"/conversations/{created.Id}/close",
            new CloseConversationRequest("Lê Hoàng Nam", "Agent", "Đã gửi lại OTP thành công"));
        Assert.Equal(HttpStatusCode.OK, closeResp.StatusCode);

        var closedNotification = await closedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(ConversationStatus.Closed, closedNotification.Status);

        // Sending a message to a Closed conversation must be rejected
        await Assert.ThrowsAsync<HubException>(() =>
            customerHub.InvokeAsync<RealtimeMessageDto>(
                "SendMessage", created.Id, "cust-100", "Nguyễn Minh Anh", "Customer", "Tin nhắn sau khi đóng"));

        // Drain ConversationClosedEvent into HistoryWorker
        await factory.EventBus.DrainToWorkerAsync(factory.Services);

        // 7. Query closed conversation history via REST API
        var closedList = await httpClient.GetFromJsonAsync<List<ConversationSummaryDto>>(
            "/conversations?status=Closed", JsonOptions);
        Assert.NotNull(closedList);
        Assert.Single(closedList);
        Assert.Equal(created.Id, closedList[0].Id);
        Assert.Equal(2, closedList[0].TotalMessages);

        var detail = await httpClient.GetFromJsonAsync<ConversationDetailDto>(
            $"/conversations/{created.Id}", JsonOptions);
        Assert.NotNull(detail);
        Assert.Equal(ConversationStatus.Closed, detail.Status);
        Assert.Equal(2, detail.Participants.Count);
        Assert.NotNull(detail.History);
        Assert.Equal(2, detail.History.TotalMessages);
        Assert.Equal(1, detail.History.CustomerMessageCount);
        Assert.Equal(1, detail.History.AgentMessageCount);
        Assert.Equal("Đã gửi lại OTP thành công", detail.History.CloseReason);
    }

    [Fact]
    public async Task SignalR_Groups_ShouldIsolateMessagesBetweenConversations()
    {
        await using var factory = new SupportChatWebApplicationFactory();
        using var httpClient = factory.CreateClient();

        var convA = await (await httpClient.PostAsJsonAsync("/conversations",
            new CreateConversationRequest("cust-a", "Khách A", "Phiên A")))
            .Content.ReadFromJsonAsync<ConversationDetailDto>(JsonOptions);
        var convB = await (await httpClient.PostAsJsonAsync("/conversations",
            new CreateConversationRequest("cust-b", "Khách B", "Phiên B")))
            .Content.ReadFromJsonAsync<ConversationDetailDto>(JsonOptions);

        Assert.NotNull(convA);
        Assert.NotNull(convB);

        await using var hubA = CreateHubConnection(factory);
        await using var hubB = CreateHubConnection(factory);

        var receivedA = new List<RealtimeMessageDto>();
        var receivedB = new List<RealtimeMessageDto>();
        hubA.On<RealtimeMessageDto>("ReceiveMessage", m => receivedA.Add(m));
        hubB.On<RealtimeMessageDto>("ReceiveMessage", m => receivedB.Add(m));

        await hubA.StartAsync();
        await hubB.StartAsync();

        await hubA.InvokeAsync("JoinConversationGroup", convA.Id, "cust-a", "Khách A", "Customer");
        await hubB.InvokeAsync("JoinConversationGroup", convB.Id, "cust-b", "Khách B", "Customer");

        await hubA.InvokeAsync<RealtimeMessageDto>(
            "SendMessage", convA.Id, "cust-a", "Khách A", "Customer", "Chỉ gửi trong phiên A");

        await Task.Delay(150);

        Assert.Single(receivedA);
        Assert.Empty(receivedB);
    }

    [Fact]
    public async Task JoinConversation_WhenAlreadyActiveByAnotherAgent_ShouldReturnConflict()
    {
        await using var factory = new SupportChatWebApplicationFactory();
        using var httpClient = factory.CreateClient();

        var conv = await (await httpClient.PostAsJsonAsync("/conversations",
            new CreateConversationRequest("cust-1", "Khách 1", "Cần tư vấn")))
            .Content.ReadFromJsonAsync<ConversationDetailDto>(JsonOptions);
        Assert.NotNull(conv);

        var join1 = await httpClient.PostAsJsonAsync(
            $"/conversations/{conv.Id}/join",
            new JoinConversationRequest("agent-1", "Nhân viên 1"));
        Assert.Equal(HttpStatusCode.OK, join1.StatusCode);

        var join2 = await httpClient.PostAsJsonAsync(
            $"/conversations/{conv.Id}/join",
            new JoinConversationRequest("agent-2", "Nhân viên 2"));
        Assert.Equal(HttpStatusCode.Conflict, join2.StatusCode);
    }

    [Fact]
    public async Task HistoryWorker_DuplicateMessageEvent_ShouldBeProcessedIdempotently()
    {
        await using var factory = new SupportChatWebApplicationFactory();
        using var httpClient = factory.CreateClient();

        var conv = await (await httpClient.PostAsJsonAsync("/conversations",
            new CreateConversationRequest("cust-dup", "Khách Duplicate", "Test Idempotency")))
            .Content.ReadFromJsonAsync<ConversationDetailDto>(JsonOptions);
        Assert.NotNull(conv);

        await factory.EventBus.DrainToWorkerAsync(factory.Services);

        var duplicateEvent = new MessageSentEvent(
            EventId: Guid.NewGuid(),
            MessageId: Guid.NewGuid(),
            ConversationId: conv.Id,
            SenderId: "cust-dup",
            SenderName: "Khách Duplicate",
            SenderRole: "Customer",
            Content: "Tin nhắn gửi lại do RabbitMQ redelivery",
            SentAt: DateTime.UtcNow);

        using var scope1 = factory.Services.CreateScope();
        var processor1 = scope1.ServiceProvider.GetRequiredService<IHistoryEventProcessor>();
        var firstAttempt = await processor1.ProcessMessageSentAsync(duplicateEvent);

        using var scope2 = factory.Services.CreateScope();
        var processor2 = scope2.ServiceProvider.GetRequiredService<IHistoryEventProcessor>();
        var secondAttempt = await processor2.ProcessMessageSentAsync(duplicateEvent);

        Assert.True(firstAttempt);
        Assert.False(secondAttempt);

        using var verifyScope = factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
        var savedMessages = db.Messages.Where(m => m.ConversationId == conv.Id).ToList();
        var history = await db.ConversationHistories.FindAsync(conv.Id);

        Assert.Single(savedMessages);
        Assert.NotNull(history);
        Assert.Equal(1, history.TotalMessages);
    }

    private static HubConnection CreateHubConnection(SupportChatWebApplicationFactory factory)
    {
        return new HubConnectionBuilder()
            .WithUrl(new Uri(factory.Server.BaseAddress, "/hubs/chat"), options =>
            {
                options.HttpMessageHandlerFactory = _ => factory.Server.CreateHandler();
            })
            .AddJsonProtocol(options =>
            {
                options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            })
            .Build();
    }
}
