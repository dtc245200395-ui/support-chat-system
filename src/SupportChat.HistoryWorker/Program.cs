using Microsoft.EntityFrameworkCore;
using SupportChat.Data;
using SupportChat.HistoryWorker.Options;
using SupportChat.HistoryWorker.Services;
using SupportChat.HistoryWorker.Workers;

var builder = Host.CreateApplicationBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=support_chat;Username=postgres;Password=postgres";

builder.Services.AddDbContext<SupportChatDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqWorkerOptions>(
    builder.Configuration.GetSection(RabbitMqWorkerOptions.SectionName));

builder.Services.AddScoped<IHistoryEventProcessor, HistoryEventProcessor>();
builder.Services.AddHostedService<HistoryConsumerWorker>();

var host = builder.Build();

// Ensure database exists when worker starts independently
await EnsureDatabaseReadyAsync(host.Services, host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Startup"));

await host.RunAsync();

static async Task EnsureDatabaseReadyAsync(IServiceProvider services, ILogger logger)
{
    const int maxRetries = 10;
    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
            await db.Database.EnsureCreatedAsync();
            logger.LogInformation("HistoryWorker database connection verified.");
            return;
        }
        catch (Exception ex) when (attempt < maxRetries)
        {
            logger.LogWarning(ex, "HistoryWorker DB init attempt {Attempt}/{MaxRetries} failed. Retrying in 2s...",
                attempt, maxRetries);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}
