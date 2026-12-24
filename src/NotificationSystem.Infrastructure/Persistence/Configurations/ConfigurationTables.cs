using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Devices;

namespace NotificationSystem.Infrastructure.Persistence.Configurations;

internal sealed class NotificationTypeConfiguration : IEntityTypeConfiguration<NotificationType>
{
    public void Configure(EntityTypeBuilder<NotificationType> builder)
    {
        builder.ToTable("NotificationTypes", table =>
            table.HasCheckConstraint("CK_NotificationTypes_BaseRankingScore", "[BaseRankingScore] BETWEEN 0 AND 100"));
        builder.Property(type => type.Id).ValueGeneratedNever();
        builder.Property(type => type.Name).HasMaxLength(100);
        builder.Property(type => type.Description).HasMaxLength(500);
        builder.Property(type => type.RowVersion).IsRowVersion();
        builder.HasIndex(type => type.Name).IsUnique();
    }
}

internal sealed class NotificationTemplateConfiguration : IEntityTypeConfiguration<NotificationTemplate>
{
    public void Configure(EntityTypeBuilder<NotificationTemplate> builder)
    {
        builder.ToTable("NotificationTemplates");
        builder.Property(template => template.Id).ValueGeneratedNever();
        builder.Property(template => template.Language).HasMaxLength(12).IsUnicode(false);
        builder.Property(template => template.TitleTemplate).HasMaxLength(200);
        builder.Property(template => template.BodyTemplate).HasMaxLength(2000);
        builder.Property(template => template.RequiredPlaceholders).HasMaxLength(2000);
        builder.HasOne(template => template.NotificationType).WithMany().HasForeignKey(template => template.NotificationTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(template => new { template.NotificationTypeId, template.Channel, template.Language, template.Version }).IsUnique();

        // The database guarantees that at most one version is active.
        builder.HasIndex(template => new { template.NotificationTypeId, template.Channel, template.Language })
            .IsUnique().HasFilter("[IsActive] = 1").HasDatabaseName("UX_NotificationTemplates_Active");
    }
}

internal sealed class DeviceConfiguration : IEntityTypeConfiguration<Device>
{
    public void Configure(EntityTypeBuilder<Device> builder)
    {
        builder.ToTable("Devices");
        builder.Property(device => device.Id).ValueGeneratedNever();
        builder.Property(device => device.UserId).HasMaxLength(100);
        builder.Property(device => device.DeviceToken).HasMaxLength(4096).IsUnicode(false).HasColumnType("varchar(4096)");
        builder.Property(device => device.TokenHash).HasMaxLength(64).IsUnicode(false).IsFixedLength();
        builder.Property(device => device.DeactivationReason).HasMaxLength(100);
        builder.HasIndex(device => device.TokenHash).IsUnique();
        builder.HasIndex(device => device.UserId).HasFilter("[IsActive] = 1").HasDatabaseName("IX_Devices_UserId_Active");
    }
}
