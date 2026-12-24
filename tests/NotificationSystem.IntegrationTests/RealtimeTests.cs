using System.Collections.Concurrent;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Contracts.Realtime;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;
using NotificationSystem.Realtime;

namespace NotificationSystem.IntegrationTests;

/// <summary>The complete path: API, SQL Server, publisher, RabbitMQ, the real Realtime service and a SignalR client.</summary>
public sealed class RealtimeTests(Containers containers) : SystemTest(containers)
{
    [Fact]
    public async Task Every_connection_of_the_recipient_receives_the_notification_and_nobody_else_does()
    {
        await using var realtime = System.CreateRealtime();
        var firstTab = await ConnectAsync(realtime, "user-1");
        var secondTab = await ConnectAsync(realtime, "user-1");
        var stranger = await ConnectAsync(realtime, "user-2");

        var id = await System.CreateNotificationAsync("MentionCreated", "user-1", SignalR);
        await TestSystem.DispatchAsync(System.CreatePublisher());

        await TestSystem.Eventually(() => Task.FromResult(firstTab.Received.Count == 1 && secondTab.Received.Count == 1));
        var push = firstTab.Received.Single();
        Assert.Equal((id, "MentionCreated", "Michael mentioned you in Distributed Systems"), (push.NotificationId, push.Type, push.Body));
        Assert.Empty(stranger.Received);
        await System.WaitForStatusAsync(id, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
    }

    [Fact]
    public async Task A_user_who_was_offline_finds_the_notification_in_the_inbox_under_the_same_identifier()
    {
        await using var realtime = System.CreateRealtime();
        await using var api = System.CreateApi();
        var publisher = System.CreatePublisher();
        var connection = await ConnectAsync(realtime, "user-1");
        var seen = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        await TestSystem.DispatchAsync(publisher);
        await TestSystem.Eventually(() => Task.FromResult(connection.Received.Count == 1));
        await connection.Hub.StopAsync(Cancel);

        var missed = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        await TestSystem.DispatchAsync(publisher);

        // Dispatched, although nobody was connected: the status says what the server did, not what the user got.
        await System.WaitForStatusAsync(missed, NotificationChannel.SignalR, DeliveryStatus.Dispatched);
        var since = connection.Received.Single().CreatedAtUtc.ToString("O");
        var inbox = await TestSystem.SignIn(api, "user-1").GetFromJsonAsync<CursorPage<InboxItem>>($"/api/notifications?sinceUtc={since}", Cancel);
        Assert.Equal([missed, seen], inbox!.Items.Select(item => item.Id));
        Assert.All(inbox.Items, item => Assert.False(item.IsRead));
    }

    [Fact]
    public async Task The_hub_rejects_anonymous_and_invalid_callers()
    {
        await using var realtime = System.CreateRealtime();

        await Assert.ThrowsAsync<HttpRequestException>(() => ConnectAsync(realtime, null));
        await Assert.ThrowsAsync<HttpRequestException>(() => ConnectAsync(realtime, null, "not-a-token"));
    }

    private static async Task<(HubConnection Hub, ConcurrentQueue<NotificationPush> Received)> ConnectAsync(
        WebApplicationFactory<RealtimeAssembly> realtime, string? userId, string? token = null)
    {
        token ??= userId is null ? null : TestSystem.CreateToken(userId);
        var hub = new HubConnectionBuilder().WithUrl($"http://localhost{RealtimeContract.HubPath}", options =>
        {
            options.HttpMessageHandlerFactory = _ => realtime.Server.CreateHandler();
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            options.AccessTokenProvider = () => Task.FromResult(token);
        }).Build();
        var received = new ConcurrentQueue<NotificationPush>();
        hub.On<NotificationPush>(RealtimeContract.ReceiveNotification, received.Enqueue);
        await hub.StartAsync(Cancel);
        return (hub, received);
    }
}
