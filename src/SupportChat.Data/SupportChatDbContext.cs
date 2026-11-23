using Microsoft.EntityFrameworkCore;
using SupportChat.Data.Entities;

namespace SupportChat.Data;

public class SupportChatDbContext(DbContextOptions<SupportChatDbContext> options) : DbContext(options)
{
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Participant> Participants => Set<Participant>();
    public DbSet<ChatMessage> Messages => Set<ChatMessage>();
    public DbSet<ConversationHistory> ConversationHistories => Set<ConversationHistory>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Conversation>(entity =>
        {
            entity.ToTable("conversations");
            entity.HasKey(c => c.Id);
            entity.Property(c => c.Title).HasMaxLength(200).IsRequired();
            entity.Property(c => c.CustomerId).HasMaxLength(100).IsRequired();
            entity.Property(c => c.CustomerName).HasMaxLength(150).IsRequired();
            entity.Property(c => c.AgentId).HasMaxLength(100);
            entity.Property(c => c.AgentName).HasMaxLength(150);
            entity.Property(c => c.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(c => c.CloseReason).HasMaxLength(500);
            entity.Property(c => c.ConcurrencyStamp).IsConcurrencyToken();

            entity.HasIndex(c => c.Status);
            entity.HasIndex(c => c.CreatedAt);
        });

        modelBuilder.Entity<Participant>(entity =>
        {
            entity.ToTable("participants");
            entity.HasKey(p => p.Id);
            entity.Property(p => p.UserId).HasMaxLength(100).IsRequired();
            entity.Property(p => p.DisplayName).HasMaxLength(150).IsRequired();
            entity.Property(p => p.Role).HasConversion<string>().HasMaxLength(20).IsRequired();

            entity.HasOne(p => p.Conversation)
                .WithMany(c => c.Participants)
                .HasForeignKey(p => p.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(p => new { p.ConversationId, p.UserId, p.Role });
        });

        modelBuilder.Entity<ChatMessage>(entity =>
        {
            entity.ToTable("messages");
            entity.HasKey(m => m.Id);
            entity.Property(m => m.SenderId).HasMaxLength(100).IsRequired();
            entity.Property(m => m.SenderName).HasMaxLength(150).IsRequired();
            entity.Property(m => m.SenderRole).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(m => m.Content).HasMaxLength(4000).IsRequired();

            entity.HasOne(m => m.Conversation)
                .WithMany(c => c.Messages)
                .HasForeignKey(m => m.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(m => new { m.ConversationId, m.SentAt });
        });

        modelBuilder.Entity<ConversationHistory>(entity =>
        {
            entity.ToTable("conversation_histories");
            entity.HasKey(h => h.ConversationId);
            entity.Property(h => h.Title).HasMaxLength(200).IsRequired();
            entity.Property(h => h.CustomerName).HasMaxLength(150).IsRequired();
            entity.Property(h => h.AgentName).HasMaxLength(150);
            entity.Property(h => h.Status).HasConversion<string>().HasMaxLength(20).IsRequired();
            entity.Property(h => h.LastMessagePreview).HasMaxLength(250);
            entity.Property(h => h.ClosedBy).HasMaxLength(150);
            entity.Property(h => h.CloseReason).HasMaxLength(500);

            entity.HasOne(h => h.Conversation)
                .WithOne(c => c.History)
                .HasForeignKey<ConversationHistory>(h => h.ConversationId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(h => h.Status);
        });

        modelBuilder.Entity<ProcessedEvent>(entity =>
        {
            entity.ToTable("processed_events");
            entity.HasKey(e => e.EventId);
            entity.Property(e => e.EventType).HasMaxLength(100).IsRequired();
            entity.HasIndex(e => e.ConversationId);
        });
    }
}
