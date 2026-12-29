namespace SupportChat.Infrastructure.Messaging;

public sealed class RabbitMqOptions
{
    public const string SectionName = "RabbitMQ";

    public string HostName { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string UserName { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string VirtualHost { get; set; } = "/";
    public string ExchangeName { get; set; } = "support-chat.events";
    public string HistoryQueueName { get; set; } = "support-chat.history-worker";
    public bool FallbackToDatabaseQueue { get; set; } = true;
}
