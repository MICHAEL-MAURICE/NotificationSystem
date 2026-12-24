using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Domain.Notifications;

/// <summary>
/// One user's inbox entry. It is written together with the notification, so it exists whether or not the user is
/// online. "Read" is a user action and is unrelated to any delivery status.
/// </summary>
public sealed class NotificationRecipient
{
    private readonly List<NotificationDelivery> _deliveries = [];

    private NotificationRecipient() { }

    internal NotificationRecipient(Guid id, Guid notificationId, string userId, DateTime createdAtUtc)
    {
        Id = id;
        NotificationId = notificationId;
        UserId = userId;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; }
    public Guid NotificationId { get; private set; }
    public NotificationMessage Notification { get; private set; } = null!;
    public string UserId { get; private set; } = null!;
    public bool IsRead { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }

    /// <summary>Copied from the notification so that the inbox can be paged from one covering index.</summary>
    public DateTime CreatedAtUtc { get; private set; }

    public IReadOnlyCollection<NotificationDelivery> Deliveries => _deliveries;

    /// <summary>
    /// Adds a delivery. A second delivery for the same channel is an explicit redelivery: a new logical delivery with
    /// its own identity, unlike a replay, which reuses the original one.
    /// </summary>
    public NotificationDelivery AddDelivery(Guid id, NotificationChannel channel, DateTime nowUtc)
    {
        var previous = _deliveries.Where(delivery => delivery.Channel == channel).ToList();
        if (previous.Any(delivery => !delivery.Status.IsTerminal()))
        {
            throw new DomainException("The channel still has a delivery in progress.");
        }

        var sequence = previous.Count == 0 ? 1 : previous.Max(delivery => delivery.Sequence) + 1;
        var delivery = new NotificationDelivery(id, NotificationId, Id, UserId, channel, sequence, nowUtc);
        _deliveries.Add(delivery);
        return delivery;
    }
}
