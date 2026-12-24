using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Notifications;
using static NotificationSystem.Domain.Notifications.DeliveryStatus;

namespace NotificationSystem.UnitTests;

public sealed class DeliveryStatusTests
{
    [Fact]
    public void A_delivery_can_fail_retry_and_succeed()
    {
        var delivery = TestData.Delivery();

        delivery.BeginAttempt(TestData.Now);
        delivery.ScheduleRetry("UNAVAILABLE", "error");
        delivery.BeginAttempt(TestData.Now);
        delivery.Succeed(Dispatched, TestData.Now);

        Assert.Equal(Dispatched, delivery.Status);
        Assert.Equal(2, delivery.AttemptCount);
        Assert.Null(delivery.LastErrorCode);
        Assert.NotNull(delivery.CompletedAtUtc);
    }

    [Fact]
    public void A_finished_delivery_cannot_start_again()
    {
        var delivery = TestData.Delivery();
        delivery.BeginAttempt(TestData.Now);
        delivery.Succeed(Dispatched, TestData.Now);

        Assert.Throws<DomainException>(() => delivery.BeginAttempt(TestData.Now));
        Assert.Throws<DomainException>(delivery.ResetForReplay);
    }

    [Fact]
    public void Only_a_failed_delivery_can_be_replayed_and_it_keeps_its_identity()
    {
        var delivery = TestData.Delivery();
        var id = delivery.Id;
        Assert.Throws<DomainException>(delivery.ResetForReplay);

        delivery.BeginAttempt(TestData.Now);
        delivery.Fail("PERMANENT", "error", TestData.Now);
        delivery.ResetForReplay();

        Assert.Equal(Pending, delivery.Status);
        Assert.Equal(id, delivery.Id);
    }

    [Theory]
    [InlineData(Pending, Dispatched, false)]
    [InlineData(Pending, Processing, true)]
    [InlineData(Processing, Processing, true)] // taken over after a crash
    [InlineData(Processing, ProviderAccepted, true)]
    [InlineData(RetryScheduled, Processing, true)]
    [InlineData(RetryScheduled, Dispatched, false)]
    [InlineData(ProviderAccepted, Failed, false)]
    [InlineData(Skipped, Processing, false)]
    public void Transitions_follow_the_rules(DeliveryStatus from, DeliveryStatus to, bool allowed) => Assert.Equal(allowed, from.CanTransitionTo(to));

    [Theory]
    [InlineData(OverallNotificationStatus.Pending, new[] { Pending, Pending })]
    [InlineData(OverallNotificationStatus.Processing, new[] { Dispatched, RetryScheduled })]
    [InlineData(OverallNotificationStatus.Processing, new[] { Pending, Failed })]
    [InlineData(OverallNotificationStatus.Completed, new[] { Dispatched, ProviderAccepted, Skipped })]
    [InlineData(OverallNotificationStatus.PartiallyCompleted, new[] { Dispatched, Failed })]
    [InlineData(OverallNotificationStatus.Failed, new[] { Failed, Failed })]
    public void The_overall_status_is_derived_from_the_deliveries(OverallNotificationStatus expected, DeliveryStatus[] deliveries) =>
        Assert.Equal(expected, OverallStatusCalculator.Calculate(deliveries));

    [Fact]
    public void A_device_that_accepted_is_never_sent_to_again()
    {
        var device = new NotificationDeviceDelivery(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), TestData.Now);
        device.Record(DeviceDeliveryStatus.Accepted, "id", null, TestData.Now);

        device.ResetForReplay(TestData.Now);
        device.GiveUp(TestData.Now);

        Assert.False(device.IsOutstanding);
        Assert.Equal(DeviceDeliveryStatus.Accepted, device.Status);
    }
}
