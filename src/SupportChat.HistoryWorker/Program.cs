using SupportChat.HistoryWorker.Services;
using SupportChat.HistoryWorker.Workers;
using SupportChat.Infrastructure.Persistence;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSupportChatInfrastructure(builder.Configuration);
builder.Services.AddScoped<HistoryEventProcessor>();
builder.Services.AddHostedService<RabbitMqHistoryWorker>();

var host = builder.Build();

await host.Services.EnsureSupportChatDatabaseAsync();
await host.RunAsync();
