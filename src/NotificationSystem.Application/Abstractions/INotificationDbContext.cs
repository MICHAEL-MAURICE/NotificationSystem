using Microsoft.EntityFrameworkCore;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Devices;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Abstractions;

public interface INotificationDbContext
{
    DbSet<NotificationType> NotificationTypes { get; }
    DbSet<NotificationTemplate> NotificationTemplates { get; }
    DbSet<NotificationMessage> NotificationMessages { get; }
    DbSet<NotificationContent> NotificationContents { get; }
    DbSet<NotificationRecipient> NotificationRecipients { get; }
    DbSet<NotificationDelivery> NotificationDeliveries { get; }
    DbSet<NotificationDeviceDelivery> NotificationDeviceDeliveries { get; }
    DbSet<NotificationDeliveryAttempt> NotificationDeliveryAttempts { get; }
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<ProcessedMessage> ProcessedMessages { get; }
    DbSet<FailedMessage> FailedMessages { get; }
    DbSet<Device> Devices { get; }

    /// <summary>Saves all tracked changes in one database transaction.</summary>
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs <paramref name="setBasedWork"/> and then saves tracked changes in the same transaction, retrying the whole
    /// unit on transient SQL Server errors. If <paramref name="setBasedWork"/> throws, nothing is saved.
    /// </summary>
    Task SaveAtomicallyAsync(Func<CancellationToken, Task> setBasedWork, CancellationToken cancellationToken);
}

/// <summary>Raised by the persistence layer when a unique index rejects a write.</summary>
public sealed class UniqueConstraintException(string message, Exception inner) : Exception(message, inner);
