namespace NotificationSystem.Domain.Configuration;

/// <summary>
/// Delivery channels. The values are powers of two so that a set of channels can be stored as one bit mask.
/// </summary>
[Flags]
public enum NotificationChannel : byte
{
    None = 0,
    SignalR = 1,
    FCM = 2,
}

public static class NotificationChannelExtensions
{
    public static readonly IReadOnlyList<NotificationChannel> All = [NotificationChannel.SignalR, NotificationChannel.FCM];

    public static bool Supports(this NotificationChannel set, NotificationChannel channel) =>
        channel != NotificationChannel.None && (set & channel) == channel;

    public static IReadOnlyList<NotificationChannel> ToList(this NotificationChannel set) =>
        [.. All.Where(channel => set.Supports(channel))];

    public static NotificationChannel ToSet(this IEnumerable<NotificationChannel> channels) =>
        channels.Aggregate(NotificationChannel.None, (set, channel) => set | channel);
}
