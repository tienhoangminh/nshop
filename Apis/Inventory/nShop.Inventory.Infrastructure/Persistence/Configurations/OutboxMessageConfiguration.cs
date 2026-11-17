using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace nShop.Inventory.Infrastructure.Persistence.Configurations;

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", table =>
        {
            table.HasCheckConstraint("ck_outbox_messages_attempt_count_nonnegative", "\"attempt_count\" >= 0");
        });

        builder.HasKey(message => message.MessageId);
        builder.HasIndex(message => new
            {
                message.PublishedAt,
                message.NextAttemptAt,
                message.LeaseUntil,
                message.DeadLetteredAt,
                message.CreatedAt
            })
            .HasDatabaseName("ix_outbox_messages_pending");

        builder.Property(message => message.MessageId).HasColumnName("message_id").ValueGeneratedNever();
        builder.Property(message => message.EventType)
            .HasColumnName("event_type")
            .HasMaxLength(300)
            .IsRequired();
        builder.Property(message => message.Payload).HasColumnName("payload").IsRequired();
        builder.Property(message => message.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(message => message.PublishedAt).HasColumnName("published_at");
        builder.Property(message => message.AttemptCount).HasColumnName("attempt_count").IsRequired();
        builder.Property(message => message.NextAttemptAt).HasColumnName("next_attempt_at");
        builder.Property(message => message.DeadLetteredAt).HasColumnName("dead_lettered_at");
        builder.Property(message => message.LastError).HasColumnName("last_error").HasMaxLength(2000);
        builder.Property(message => message.LeaseId).HasColumnName("lease_id");
        builder.Property(message => message.LeaseUntil).HasColumnName("lease_until");
    }
}
