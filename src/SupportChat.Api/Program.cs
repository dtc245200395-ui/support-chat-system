using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using SupportChat.Api.Hubs;
using SupportChat.Api.Services;
using SupportChat.Data;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? "Host=localhost;Port=5432;Database=support_chat;Username=postgres;Password=postgres";

builder.Services.AddDbContext<SupportChatDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.Configure<RabbitMqOptions>(
    builder.Configuration.GetSection(RabbitMqOptions.SectionName));

builder.Services.AddSingleton<IRabbitMqPublisher, RabbitMqPublisher>();
builder.Services.AddScoped<IChatService, ChatService>();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    });

builder.Services.AddOpenApi();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.AllowAnyHeader()
            .AllowAnyMethod()
            .SetIsOriginAllowed(_ => true)
            .AllowCredentials();
    });
});

var app = builder.Build();

// Ensure database tables are created with retry (helpful in Docker Compose startup)
await EnsureDatabaseInitializedAsync(app.Services, app.Logger);

app.UseCors();
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapOpenApi("/openapi/v1.json");
app.MapGet("/health", () => Results.Ok(new
{
    service = "SupportChat.Api",
    status = "Healthy",
    timestamp = DateTime.UtcNow
}));

app.MapControllers();
app.MapHub<ChatHub>("/hubs/chat");

app.Run();

static async Task EnsureDatabaseInitializedAsync(IServiceProvider services, ILogger logger)
{
    const int maxRetries = 10;
    for (var attempt = 1; attempt <= maxRetries; attempt++)
    {
        try
        {
            using var scope = services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
            await db.Database.EnsureCreatedAsync();
            logger.LogInformation("Database schema verified successfully.");
            return;
        }
        catch (Exception ex) when (attempt < maxRetries)
        {
            logger.LogWarning(ex, "Database initialization attempt {Attempt}/{MaxRetries} failed. Retrying in 2s...",
                attempt, maxRetries);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

public partial class Program;
