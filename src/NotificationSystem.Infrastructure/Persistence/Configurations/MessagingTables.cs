using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Infrastructure.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public const string ClaimIndex = "IX_OutboxMessages_Claim";
    public const string LeaseIndex = "IX_OutboxMessages_Lease";

    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.MessageType).HasMaxLength(100).IsUnicode(false);
        builder.Property(message => message.Payload).HasMaxLength(4000);
        builder.Property(message => message.CorrelationId).HasMaxLength(64);
        builder.Property(message => message.TraceParent).HasMaxLength(64).IsUnicode(false);
        builder.Property(message => message.LockOwner).HasMaxLength(100);
        builder.Property(message => message.LastError).HasMaxLength(1000);
        builder.HasOne<NotificationDelivery>().WithMany().HasForeignKey(message => message.NotificationDeliveryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(message => message.NotificationDeliveryId);

        // Holds only waiting rows (0 = Pending, 3 = RetryScheduled), so its size follows the backlog, not the history.
        // Within one (channel, base score) range it is ordered by age, which is what the claim query relies on.
        builder.HasIndex(message => new { message.Channel, message.BaseRankingScore, message.CreatedAtUtc, message.Id })
            .IncludeProperties(message => new { message.Status, message.AvailableAtUtc })
            .HasFilter("[Status] IN (0, 3)").HasDatabaseName(ClaimIndex);

        // Holds only claimed rows (1 = Processing). Finding abandoned leases is one seek.
        builder.HasIndex(message => message.LockedUntilUtc)
            .IncludeProperties(message => new { message.Status })
            .HasFilter("[Status] = 1").HasDatabaseName(LeaseIndex);

        // Used by retention (2 = Published).
        builder.HasIndex(message => message.PublishedAtUtc)
            .HasFilter("[Status] = 2").HasDatabaseName("IX_OutboxMessages_Published");
    }
}

internal sealed class ProcessedMessageConfiguration : IEntityTypeConfiguration<ProcessedMessage>
{
    public void Configure(EntityTypeBuilder<ProcessedMessage> builder)
    {
        builder.ToTable("ProcessedMessages");
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.ConsumerName).HasMaxLength(100).IsUnicode(false);
        builder.Property(message => message.LockOwner).HasMaxLength(100);
        builder.Property(message => message.LastError).HasMaxLength(1000);

        // The heart of the idempotent consumer. There is deliberately no foreign key: this table outlives the outbox.
        builder.HasIndex(message => new { message.MessageId, message.ConsumerName }).IsUnique();
        builder.HasIndex(message => message.ProcessedAtUtc);
    }
}

internal sealed class FailedMessageConfiguration : IEntityTypeConfiguration<FailedMessage>
{
    public void Configure(EntityTypeBuilder<FailedMessage> builder)
    {
        builder.ToTable("FailedMessages");
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.Payload).HasColumnType("nvarchar(max)");
        builder.Property(message => message.ErrorCode).HasMaxLength(100);
        builder.Property(message => message.Error).HasMaxLength(1000);
        builder.Property(message => message.ReplayedBy).HasMaxLength(100);
        builder.Property(message => message.RowVersion).IsRowVersion();
        builder.HasIndex(message => new { message.FailedAtUtc, message.Id }).IsDescending();
    }
}
