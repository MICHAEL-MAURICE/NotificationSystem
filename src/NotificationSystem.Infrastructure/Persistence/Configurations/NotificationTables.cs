using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Devices;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Infrastructure.Persistence.Configurations;

internal sealed class NotificationMessageConfiguration : IEntityTypeConfiguration<NotificationMessage>
{
    public void Configure(EntityTypeBuilder<NotificationMessage> builder)
    {
        builder.ToTable("NotificationMessages");
        builder.Property(message => message.Id).ValueGeneratedNever();
        builder.Property(message => message.NotificationTypeName).HasMaxLength(100);
        builder.Property(message => message.Language).HasMaxLength(12).IsUnicode(false);
        builder.Property(message => message.CorrelationId).HasMaxLength(64);
        builder.Property(message => message.CreatedBy).HasMaxLength(100);
        builder.Property(message => message.IdempotencyKey).HasMaxLength(100);
        builder.Property(message => message.RequestHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();

        builder.HasOne<NotificationType>().WithMany().HasForeignKey(message => message.NotificationTypeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(message => message.Contents).WithOne().HasForeignKey(content => content.NotificationId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(message => message.Recipients).WithOne(recipient => recipient.Notification)
            .HasForeignKey(recipient => recipient.NotificationId).OnDelete(DeleteBehavior.Cascade);

        // Keys belong to a caller, so two producers cannot collide with or probe each other's keys.
        builder.HasIndex(message => new { message.CreatedBy, message.IdempotencyKey }).IsUnique()
            .HasFilter("[IdempotencyKey] IS NOT NULL").HasDatabaseName("UX_NotificationMessages_IdempotencyKey");
        builder.HasIndex(message => message.CorrelationId);
        builder.HasIndex(message => message.CreatedAtUtc);
    }
}

internal sealed class NotificationContentConfiguration : IEntityTypeConfiguration<NotificationContent>
{
    public void Configure(EntityTypeBuilder<NotificationContent> builder)
    {
        builder.ToTable("NotificationContents");
        builder.HasKey(content => new { content.NotificationId, content.Channel });
        builder.Property(content => content.Title).HasMaxLength(200);
        builder.Property(content => content.Body).HasMaxLength(2000);
        builder.HasOne<NotificationTemplate>().WithMany().HasForeignKey(content => content.TemplateId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class NotificationRecipientConfiguration : IEntityTypeConfiguration<NotificationRecipient>
{
    public void Configure(EntityTypeBuilder<NotificationRecipient> builder)
    {
        builder.ToTable("NotificationRecipients");
        builder.Property(recipient => recipient.Id).ValueGeneratedNever();
        builder.Property(recipient => recipient.UserId).HasMaxLength(100);
        builder.HasMany(recipient => recipient.Deliveries).WithOne().HasForeignKey(delivery => delivery.NotificationRecipientId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(recipient => new { recipient.NotificationId, recipient.UserId }).IsUnique();

        // Serves the inbox page in index order, without a sort. Both indexes need explicit names: EF Core treats two
        // unnamed indexes on the same columns as one.
        builder.HasIndex(recipient => new { recipient.UserId, recipient.CreatedAtUtc, recipient.NotificationId }, "IX_NotificationRecipients_Inbox")
            .IsDescending(false, true, true).IncludeProperties(recipient => new { recipient.IsRead, recipient.ReadAtUtc });

        // Serves the unread count and the unread filter. It stays small because reading removes the row.
        builder.HasIndex(recipient => new { recipient.UserId, recipient.CreatedAtUtc, recipient.NotificationId }, "IX_NotificationRecipients_Unread")
            .IsDescending(false, true, true).IncludeProperties(recipient => new { recipient.IsRead, recipient.ReadAtUtc })
            .HasFilter("[IsRead] = 0");
    }
}

internal sealed class NotificationDeliveryConfiguration : IEntityTypeConfiguration<NotificationDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDelivery> builder)
    {
        builder.ToTable("NotificationDeliveries");
        builder.Property(delivery => delivery.Id).ValueGeneratedNever();
        builder.Property(delivery => delivery.UserId).HasMaxLength(100);
        builder.Property(delivery => delivery.LastErrorCode).HasMaxLength(100);
        builder.Property(delivery => delivery.LastError).HasMaxLength(1000);
        builder.Property(delivery => delivery.RowVersion).IsRowVersion();
        builder.HasIndex(delivery => new { delivery.NotificationRecipientId, delivery.Channel, delivery.Sequence }).IsUnique();
        builder.HasIndex(delivery => delivery.NotificationId);
    }
}

internal sealed class NotificationDeviceDeliveryConfiguration : IEntityTypeConfiguration<NotificationDeviceDelivery>
{
    public void Configure(EntityTypeBuilder<NotificationDeviceDelivery> builder)
    {
        builder.ToTable("NotificationDeviceDeliveries");
        builder.Property(device => device.Id).ValueGeneratedNever();
        builder.Property(device => device.ProviderMessageId).HasMaxLength(256);
        builder.Property(device => device.LastErrorCode).HasMaxLength(100);
        builder.HasOne<NotificationDelivery>().WithMany().HasForeignKey(device => device.NotificationDeliveryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Device>().WithMany().HasForeignKey(device => device.DeviceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(device => new { device.NotificationDeliveryId, device.DeviceId }).IsUnique();
    }
}

internal sealed class NotificationDeliveryAttemptConfiguration : IEntityTypeConfiguration<NotificationDeliveryAttempt>
{
    public void Configure(EntityTypeBuilder<NotificationDeliveryAttempt> builder)
    {
        builder.ToTable("NotificationDeliveryAttempts");
        builder.Property(attempt => attempt.Id).ValueGeneratedNever();
        builder.Property(attempt => attempt.ProviderMessageId).HasMaxLength(256);
        builder.Property(attempt => attempt.ErrorCode).HasMaxLength(100);
        builder.Property(attempt => attempt.ErrorMessage).HasMaxLength(1000);
        builder.HasOne<NotificationDelivery>().WithMany().HasForeignKey(attempt => attempt.NotificationDeliveryId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Device>().WithMany().HasForeignKey(attempt => attempt.DeviceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(attempt => new { attempt.NotificationDeliveryId, attempt.StartedAtUtc });
        builder.HasIndex(attempt => attempt.StartedAtUtc);
    }
}
