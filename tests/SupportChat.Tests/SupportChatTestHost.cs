using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SupportChat.Api.Services;
using SupportChat.Contracts.Events;
using SupportChat.Data;
using SupportChat.HistoryWorker.Services;

namespace SupportChat.Tests;

public sealed record PublishedEnvelope(string RoutingKey, IIntegrationEvent Event);

public sealed class InMemoryRabbitMqPublisher : IRabbitMqPublisher
{
    public ConcurrentQueue<PublishedEnvelope> PublishedEvents { get; } = new();

    public Task PublishAsync<TEvent>(string routingKey, TEvent @event, CancellationToken cancellationToken = default)
        where TEvent : IIntegrationEvent
    {
        PublishedEvents.Enqueue(new PublishedEnvelope(routingKey, @event));
        return Task.CompletedTask;
    }

    public async Task DrainToWorkerAsync(IServiceProvider services)
    {
        while (PublishedEvents.TryDequeue(out var envelope))
        {
            using var scope = services.CreateScope();
            var processor = scope.ServiceProvider.GetRequiredService<IHistoryEventProcessor>();

            switch (envelope.Event)
            {
                case ConversationCreatedEvent e:
                    await processor.ProcessConversationCreatedAsync(e);
                    break;
                case AgentJoinedEvent e:
                    await processor.ProcessAgentJoinedAsync(e);
                    break;
                case MessageSentEvent e:
                    await processor.ProcessMessageSentAsync(e);
                    break;
                case ConversationClosedEvent e:
                    await processor.ProcessConversationClosedAsync(e);
                    break;
            }
        }
    }
}

public sealed class SupportChatWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly SqliteConnection _sqliteConnection;

    public InMemoryRabbitMqPublisher EventBus { get; } = new();

    public SupportChatWebApplicationFactory()
    {
        _sqliteConnection = new SqliteConnection("DataSource=:memory:");
        _sqliteConnection.Open();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IDbContextOptionsConfiguration<SupportChatDbContext>>();
            services.RemoveAll<DbContextOptions<SupportChatDbContext>>();
            services.RemoveAll<SupportChatDbContext>();
            services.RemoveAll<IRabbitMqPublisher>();

            services.AddDbContext<SupportChatDbContext>(options =>
                options.UseSqlite(_sqliteConnection));

            services.AddSingleton<IRabbitMqPublisher>(EventBus);
            services.AddScoped<IHistoryEventProcessor, HistoryEventProcessor>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _sqliteConnection.Dispose();
        }
    }
}
