using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using SupportChat.Infrastructure.Messaging;
using SupportChat.Infrastructure.Runtime;

namespace SupportChat.Infrastructure.Persistence;

public static class DatabaseSetupExtensions
{
    public static IServiceCollection AddSupportChatInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var state = new RuntimeInfrastructureState();
        var postgresConnection = configuration.GetConnectionString("DefaultConnection")
            ?? "Host=localhost;Port=5432;Database=supportchat;Username=supportchat;Password=supportchat_password";
        var autoFallback = configuration.GetValue("Database:AutoFallbackToSqlite", true);
        var configuredSqlitePath = configuration["Database:SqlitePath"] ?? "data/supportchat.db";

        var useSqlite = false;
        if (string.Equals(configuration["Database:Provider"], "Sqlite", StringComparison.OrdinalIgnoreCase))
        {
            useSqlite = true;
        }
        else if (autoFallback && !CanReachPostgres(postgresConnection))
        {
            useSqlite = true;
        }

        if (useSqlite)
        {
            var resolvedPath = ResolveSharedSqlitePath(configuredSqlitePath);
            Directory.CreateDirectory(Path.GetDirectoryName(resolvedPath)!);
            var sqliteConnection = $"Data Source={resolvedPath};Cache=Shared";

            state.DatabaseProvider = "SQLite (Local Fallback - Docker PostgreSQL offline)";
            state.DatabaseTarget = resolvedPath;
            state.UsingSqliteFallback = true;

            services.AddDbContext<SupportChatDbContext>(options =>
                options.UseSqlite(sqliteConnection));
        }
        else
        {
            state.DatabaseProvider = "PostgreSQL";
            state.DatabaseTarget = RedactConnectionString(postgresConnection);
            state.UsingSqliteFallback = false;

            services.AddDbContext<SupportChatDbContext>(options =>
                options.UseNpgsql(postgresConnection));
        }

        var rabbitOptions = new RabbitMqOptions();
        configuration.GetSection(RabbitMqOptions.SectionName).Bind(rabbitOptions);
        state.BrokerTarget = $"{rabbitOptions.HostName}:{rabbitOptions.Port}/{rabbitOptions.ExchangeName}";

        services.AddSingleton(state);
        services.Configure<RabbitMqOptions>(configuration.GetSection(RabbitMqOptions.SectionName));
        services.AddSingleton<IChatEventPublisher, RabbitMqChatEventPublisher>();

        return services;
    }

    public static async Task EnsureSupportChatDatabaseAsync(
        this IServiceProvider services,
        CancellationToken cancellationToken = default)
    {
        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SupportChatDbContext>();
        var state = scope.ServiceProvider.GetRequiredService<RuntimeInfrastructureState>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseStartup");

        await db.Database.EnsureCreatedAsync(cancellationToken);

        if (state.UsingSqliteFallback)
        {
            await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;", cancellationToken);
            await db.Database.ExecuteSqlRawAsync("PRAGMA busy_timeout=5000;", cancellationToken);
        }

        logger.LogInformation("Database ready using {Provider} ({Target})", state.DatabaseProvider, state.DatabaseTarget);
    }

    public static string ResolveSharedSqlitePath(string configuredPath)
    {
        if (Path.IsPathRooted(configuredPath))
        {
            return configuredPath;
        }

        var current = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "SupportChat.slnx")))
            {
                return Path.GetFullPath(Path.Combine(current.FullName, configuredPath));
            }
            current = current.Parent;
        }

        var baseDir = new DirectoryInfo(AppContext.BaseDirectory);
        while (baseDir is not null)
        {
            if (File.Exists(Path.Combine(baseDir.FullName, "SupportChat.slnx")))
            {
                return Path.GetFullPath(Path.Combine(baseDir.FullName, configuredPath));
            }
            baseDir = baseDir.Parent;
        }

        return Path.GetFullPath(configuredPath);
    }

    private static bool CanReachPostgres(string connectionString)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            var host = string.IsNullOrWhiteSpace(builder.Host) ? "localhost" : builder.Host;
            var port = builder.Port > 0 ? builder.Port : 5432;

            using var tcp = new TcpClient();
            var connectTask = tcp.ConnectAsync(host, port);
            return connectTask.Wait(TimeSpan.FromMilliseconds(700)) && tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    private static string RedactConnectionString(string connectionString)
    {
        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            return $"{builder.Host}:{builder.Port}/{builder.Database}";
        }
        catch
        {
            return "PostgreSQL";
        }
    }
}
