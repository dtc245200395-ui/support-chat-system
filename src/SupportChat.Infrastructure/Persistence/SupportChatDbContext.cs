using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SupportChat.Infrastructure.Entities;

namespace SupportChat.Infrastructure.Persistence;

public sealed class SupportChatDbContext(DbContextOptions<SupportChatDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Participant> Participants => Set<Participant>();
    public DbSet<ChatMessage> Messages => Set<ChatMessage>();
    public DbSet<ConversationHistory> ConversationHistories => Set<ConversationHistory>();
    public DbSet<ConversationAuditEvent> ConversationAuditEvents => Set<ConversationAuditEvent>();
    public DbSet<PendingEventRecord> PendingEvents => Set<PendingEventRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.ToTable("conversations");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.ClosedBy).HasMaxLength(120);
            entity.Property(x => x.ResolutionNote).HasMaxLength(1000);
            entity.HasIndex(x => x.Status);
            entity.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<Participant>(entity =>
        {
            entity.ToTable("participants");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ExternalId).HasMaxLength(120).IsRequired();
            entity.Property(x => x.DisplayName).HasMaxLength(120).IsRequired();
            entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.HasOne(x => x.Conversation)
                .WithMany(c => c.Participants)
                .HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.ConversationId);
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.SenderId).HasMaxLength(120).IsRequired();
            entity.Property(x => x.SenderName).HasMaxLength(120).IsRequired();
            entity.Property(x => x.SenderRole).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.Content).HasMaxLength(4000).IsRequired();
            entity.HasOne(x => x.Conversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.ConversationId, x.SentAt });
        });

        modelBuilder.Entity<ConversationHistory>(entity =>
        {
            entity.ToTable("conversation_histories");
            entity.HasKey(x => x.ConversationId);
            entity.Property(x => x.Subject).HasMaxLength(200).IsRequired();
            entity.Property(x => x.CustomerName).HasMaxLength(120).IsRequired();
            entity.Property(x => x.AgentName).HasMaxLength(120);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.LastMessagePreview).HasMaxLength(300);
            entity.HasOne(x => x.Conversation)
                .WithOne(c => c.History)
                .HasForeignKey<ConversationHistory>(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.Status);
        });

        modelBuilder.Entity<ConversationAuditEvent>(entity =>
        {
            entity.ToTable("conversation_audit_events");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.EventType).HasMaxLength(64).IsRequired();
            entity.Property(x => x.Summary).HasMaxLength(500).IsRequired();
            entity.HasIndex(x => x.EventId).IsUnique();
            entity.HasIndex(x => new { x.ConversationId, x.OccurredAt });
            entity.HasOne(x => x.History)
                .WithMany(h => h.AuditEvents)
                .HasForeignKey(x => x.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PendingEventRecord>(entity =>
        {
            entity.ToTable("pending_events");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.RoutingKey).HasMaxLength(100).IsRequired();
            entity.Property(x => x.PayloadJson).IsRequired();
            entity.HasIndex(x => new { x.ProcessedAt, x.CreatedAt });
        });

        if (Database.ProviderName == "Microsoft.EntityFrameworkCore.Sqlite")
        {
            var dtoConverter = new ValueConverter<DateTimeOffset, string>(
                v => v.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ"),
                v => DateTimeOffset.Parse(v));

            var nullableDtoConverter = new ValueConverter<DateTimeOffset?, string?>(
                v => v.HasValue ? v.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") : null,
                v => string.IsNullOrEmpty(v) ? null : DateTimeOffset.Parse(v));

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(dtoConverter);
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(nullableDtoConverter);
                    }
                }
            }
        }
    }
}
