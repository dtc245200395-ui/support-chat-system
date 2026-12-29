namespace SupportChat.Infrastructure.Runtime;

public sealed class RuntimeInfrastructureState
{
    public string DatabaseProvider { get; set; } = "PostgreSQL";
    public string DatabaseTarget { get; set; } = string.Empty;
    public bool UsingSqliteFallback { get; set; }

    public string BrokerMode { get; set; } = "RabbitMQ";
    public string BrokerTarget { get; set; } = string.Empty;
    public bool UsingDatabaseQueueFallback { get; set; }
    public string? LastBrokerError { get; set; }
}
