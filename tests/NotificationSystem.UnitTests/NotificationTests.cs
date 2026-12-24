using NotificationSystem.Application.Notifications;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.UnitTests;

public sealed class NotificationTests
{
    [Fact]
    public void Every_recipient_gets_one_delivery_per_channel()
    {
        var notification = TestData.Notification(null, NotificationChannel.SignalR, NotificationChannel.FCM);

        notification.AddRecipient("user-1", Guid.NewGuid);
        notification.AddRecipient("user-2", Guid.NewGuid);

        var deliveries = notification.Recipients.SelectMany(recipient => recipient.Deliveries).ToList();
        Assert.Equal(4, deliveries.Count);
        Assert.Equal(4, deliveries.Select(delivery => delivery.Id).Distinct().Count());
        Assert.All(deliveries, delivery => Assert.Equal(DeliveryStatus.Pending, delivery.Status));
    }

    [Fact]
    public void A_recipient_cannot_be_added_twice()
    {
        var notification = TestData.Notification(null, NotificationChannel.SignalR);
        notification.AddRecipient("user-1", Guid.NewGuid);

        Assert.Throws<DomainException>(() => notification.AddRecipient("user-1", Guid.NewGuid));
    }

    [Fact]
    public void A_redelivery_has_a_new_identity_and_needs_the_previous_one_to_be_finished()
    {
        var recipient = TestData.Notification(null, NotificationChannel.SignalR).AddRecipient("user-1", Guid.NewGuid);
        var original = recipient.Deliveries.Single();
        Assert.Throws<DomainException>(() => recipient.AddDelivery(Guid.NewGuid(), NotificationChannel.SignalR, TestData.Now));

        original.BeginAttempt(TestData.Now);
        original.Succeed(DeliveryStatus.Dispatched, TestData.Now);
        var second = recipient.AddDelivery(Guid.NewGuid(), NotificationChannel.SignalR, TestData.Now);

        Assert.Equal(2, second.Sequence);
        Assert.NotEqual(original.Id, second.Id);
    }

    [Fact]
    public void A_type_needs_a_channel() => Assert.Throws<DomainException>(() => TestData.Type(channels: NotificationChannel.None));

    [Theory]
    [InlineData("SignalR", true)]
    [InlineData("fcm", true)]
    [InlineData("Email", false)]
    [InlineData("SMS", false)]
    [InlineData("3", false)]
    [InlineData("SignalR,FCM", false)]
    public async Task Only_the_two_channels_are_accepted(string channel, bool valid)
    {
        var result = await ValidateAsync(new CreateNotificationRequest("CommentCreated", ["user-1"], [channel], "en", null));

        Assert.Equal(valid, result);
    }

    [Fact]
    public async Task Incomplete_requests_are_rejected()
    {
        Assert.False(await ValidateAsync(new CreateNotificationRequest("", ["user-1"], ["FCM"], null, null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest("X", [], ["FCM"], null, null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest("X", null!, ["FCM"], null, null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest("X", ["user-1"], [], null, null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest("X", ["user-1"], null!, null, null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest("X", ["user-1"], ["FCM"], "not a language", null)));
        Assert.False(await ValidateAsync(new CreateNotificationRequest(
            "X", [.. Enumerable.Range(0, 1001).Select(i => $"user-{i}")], ["FCM"], null, null)));
    }

    [Fact]
    public void Generated_identifiers_sort_by_time_in_SQL_Server_order()
    {
        var start = new DateTimeOffset(TestData.Now);
        var ids = Enumerable.Range(0, 100)
            .Select(i => new System.Data.SqlTypes.SqlGuid(SequentialGuid.Create(start.AddMilliseconds(i)))).ToList();

        Assert.Equal(ids.Order(), ids);
    }

    private static async Task<bool> ValidateAsync(CreateNotificationRequest request) =>
        (await new CreateNotificationValidator().ValidateAsync(
            new CreateNotificationCommand(request, "caller", null, "correlation"), TestContext.Current.CancellationToken)).IsValid;
}
