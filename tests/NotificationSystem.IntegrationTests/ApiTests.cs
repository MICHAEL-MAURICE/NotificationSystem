using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.IntegrationTests;

public sealed class ApiTests(Containers containers) : SystemTest(containers)
{
    private static CreateNotificationRequest Comment(params string[] users) => new(
        "CommentCreated", users, [SignalR, Fcm], "en",
        new Dictionary<string, string> { ["SenderName"] = "Michael", ["PostTitle"] = "Distributed Systems" });

    [Fact]
    public async Task Creating_a_notification_saves_everything_and_returns_before_delivery()
    {
        await using var api = System.CreateApi();
        var producer = TestSystem.SignIn(api, "service", Roles.Producer);
        producer.DefaultRequestHeaders.Add("X-Correlation-Id", "trace-me");

        var response = await producer.PostAsJsonAsync("/api/notifications", Comment("user-1", "user-2", "user-1"), Cancel);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var id = (await response.Content.ReadFromJsonAsync<CreateNotificationResponse>(Cancel))!.NotificationId;
        await using var db = System.CreateDbContext();
        Assert.Equal(2, await db.NotificationRecipients.CountAsync(row => row.NotificationId == id, Cancel));
        Assert.Equal(4, await db.NotificationDeliveries.CountAsync(row => row.NotificationId == id, Cancel));
        var outbox = await db.OutboxMessages.Where(row => row.NotificationId == id).ToListAsync(Cancel);
        Assert.Equal(4, outbox.Count);
        Assert.All(outbox, row => Assert.Equal((OutboxStatus.Pending, 50, "trace-me"), (row.Status, row.BaseRankingScore, row.CorrelationId)));
        Assert.Equal("Michael commented on your post: Distributed Systems",
            (await db.NotificationContents.FirstAsync(row => row.NotificationId == id, Cancel)).Body);
    }

    [Fact]
    public async Task If_the_outbox_insert_fails_nothing_is_saved()
    {
        await using (var db = System.CreateDbContext())
        {
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER dbo.RejectOutbox ON dbo.OutboxMessages AFTER INSERT AS THROW 50001, 'Simulated failure', 1;", Cancel);
        }

        await using var api = System.CreateApi();
        var response = await TestSystem.SignIn(api, "service", Roles.Producer).PostAsJsonAsync("/api/notifications", Comment("user-1"), Cancel);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("Simulated failure", await response.Content.ReadAsStringAsync(Cancel));
        await using var check = System.CreateDbContext();
        Assert.False(await check.NotificationMessages.AnyAsync(Cancel));
        Assert.False(await check.NotificationContents.AnyAsync(Cancel));
        Assert.False(await check.NotificationRecipients.AnyAsync(Cancel));
        Assert.False(await check.NotificationDeliveries.AnyAsync(Cancel));
        Assert.False(await check.OutboxMessages.AnyAsync(Cancel));
    }

    [Fact]
    public async Task Concurrent_requests_with_the_same_idempotency_key_create_one_notification()
    {
        await using var api = System.CreateApi();
        var producer = TestSystem.SignIn(api, "service", Roles.Producer);
        producer.DefaultRequestHeaders.Add("Idempotency-Key", "comment-1");

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(async _ =>
        {
            var response = await producer.PostAsJsonAsync("/api/notifications", Comment("user-1"), Cancel);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<CreateNotificationResponse>(Cancel))!;
        }));

        Assert.Single(responses.Select(response => response.NotificationId).Distinct());
        Assert.Equal(1, responses.Count(response => !response.Duplicate));
        await using var db = System.CreateDbContext();
        Assert.Equal(1, await db.NotificationMessages.CountAsync(Cancel));

        // The same key with different content is a client error, and another caller may use the same key.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await producer.PostAsJsonAsync("/api/notifications", Comment("user-2"), Cancel)).StatusCode);
        var other = TestSystem.SignIn(api, "other-service", Roles.Producer);
        other.DefaultRequestHeaders.Add("Idempotency-Key", "comment-1");
        Assert.Equal(HttpStatusCode.Accepted, (await other.PostAsJsonAsync("/api/notifications", Comment("user-2"), Cancel)).StatusCode);
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_with_details()
    {
        await using var api = System.CreateApi();
        var producer = TestSystem.SignIn(api, "service", Roles.Producer);

        await AssertRejectedAsync(Comment("user-1") with { NotificationType = "Unknown" }, "notificationType");
        await AssertRejectedAsync(Comment("user-1") with { Channels = ["Email"] }, "not a supported channel");
        await AssertRejectedAsync(Comment("user-1") with { Placeholders = null }, "PostTitle, SenderName");
        await AssertRejectedAsync(Comment(), "RecipientIds");

        async Task AssertRejectedAsync(CreateNotificationRequest request, string expected)
        {
            var response = await producer.PostAsJsonAsync("/api/notifications", request, Cancel);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(expected, await response.Content.ReadAsStringAsync(Cancel));
        }
    }

    [Fact]
    public async Task Callers_need_the_right_role()
    {
        await using var api = System.CreateApi();
        var user = TestSystem.SignIn(api, "user-1");

        Assert.Equal(HttpStatusCode.Unauthorized, (await api.CreateClient().GetAsync("/api/notifications", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await user.PostAsJsonAsync("/api/notifications", Comment("user-2"), Cancel)).StatusCode);
        foreach (var path in new[] { "notification-types", "templates", "outbox", "failed-messages", $"notifications/{Guid.NewGuid()}/deliveries" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/api/admin/{path}", Cancel)).StatusCode);
            var expected = path.StartsWith("notifications/") ? HttpStatusCode.NotFound : HttpStatusCode.OK;
            Assert.Equal(expected, (await TestSystem.SignIn(api, "boss", Roles.Admin).GetAsync($"/api/admin/{path}", Cancel)).StatusCode);
        }
    }

    [Fact]
    public async Task The_inbox_pages_filters_counts_and_marks_as_read()
    {
        var ids = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            ids.Add(await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR));
        }

        await using var api = System.CreateApi();
        var user = TestSystem.SignIn(api, "user-1");

        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = await user.GetFromJsonAsync<CursorPage<InboxItem>>($"/api/notifications?pageSize=2&cursor={cursor}", Cancel);
            seen.AddRange(page!.Items.Select(item => item.Id));
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        Assert.Equal(Enumerable.Reverse(ids), seen);

        Assert.Equal(HttpStatusCode.NoContent, (await user.PatchAsync($"/api/notifications/{ids[0]}/read", null, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await user.PatchAsync($"/api/notifications/{ids[0]}/read", null, Cancel)).StatusCode);
        Assert.Equal(4, (await user.GetFromJsonAsync<UnreadCountResponse>("/api/notifications/unread-count", Cancel))!.Count);
        Assert.Equal(ids[0], Assert.Single((await user.GetFromJsonAsync<CursorPage<InboxItem>>("/api/notifications?isRead=true", Cancel))!.Items).Id);

        var response = await user.PatchAsync("/api/notifications/read-all", null, Cancel);
        Assert.Equal(4, (await response.Content.ReadFromJsonAsync<MarkAllReadResponse>(Cancel))!.Updated);
        Assert.Equal(0, (await user.GetFromJsonAsync<UnreadCountResponse>("/api/notifications/unread-count", Cancel))!.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await user.GetAsync("/api/notifications?cursor=garbage", Cancel)).StatusCode);
    }

    [Fact]
    public async Task Users_cannot_reach_each_others_data()
    {
        var id = await System.CreateNotificationAsync("CommentCreated", "user-1", SignalR);
        var deviceId = await System.RegisterDeviceAsync("user-1", "token-1");
        await using var api = System.CreateApi();
        var intruder = TestSystem.SignIn(api, "user-2");

        Assert.Equal(HttpStatusCode.NotFound, (await intruder.GetAsync($"/api/notifications/{id}", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.PatchAsync($"/api/notifications/{id}/read", null, Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await intruder.DeleteAsync($"/api/devices/{deviceId}", Cancel)).StatusCode);
        Assert.Empty((await intruder.GetFromJsonAsync<CursorPage<InboxItem>>("/api/notifications", Cancel))!.Items);
        Assert.Equal(HttpStatusCode.OK, (await TestSystem.SignIn(api, "user-1").GetAsync($"/api/notifications/{id}", Cancel)).StatusCode);
    }

    [Fact]
    public async Task An_administrator_can_change_ranking_and_templates_for_new_notifications_only()
    {
        var before = await System.CreateNotificationAsync("LikeReceived", "user-1", SignalR);
        await using var api = System.CreateApi();
        var admin = TestSystem.SignIn(api, "boss", Roles.Admin);

        var type = (await admin.GetFromJsonAsync<List<NotificationTypeResponse>>("/api/admin/notification-types", Cancel))!
            .Single(row => row.Name == "LikeReceived");
        (await admin.PutAsJsonAsync($"/api/admin/notification-types/{type.Id}/ranking", new UpdateRankingRequest(70), Cancel)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PutAsJsonAsync($"/api/admin/notification-types/{type.Id}/ranking", new UpdateRankingRequest(101), Cancel)).StatusCode);

        var template = (await admin.GetFromJsonAsync<List<TemplateResponse>>("/api/admin/templates?notificationType=LikeReceived", Cancel))!
            .Single(row => row is { Channel: SignalR, Language: "en" });
        var update = new UpdateTemplateRequest("Someone likes you", "{SenderName} likes {PostTitle}!", ["SenderName", "PostTitle"], true);
        var updated = await (await admin.PutAsJsonAsync($"/api/admin/templates/{template.Id}", update, Cancel)).Content.ReadFromJsonAsync<TemplateResponse>(Cancel);
        Assert.Equal(2, updated!.Version);

        var after = await System.CreateNotificationAsync("LikeReceived", "user-1", SignalR);
        var user = TestSystem.SignIn(api, "user-1");
        Assert.Equal("Michael liked your post: Distributed Systems", (await user.GetFromJsonAsync<InboxItem>($"/api/notifications/{before}", Cancel))!.Body);
        Assert.Equal("Michael likes Distributed Systems!", (await user.GetFromJsonAsync<InboxItem>($"/api/notifications/{after}", Cancel))!.Body);
        Assert.Equal(20, (await System.GetOutboxAsync(before, NotificationChannel.SignalR)).BaseRankingScore);
        Assert.Equal(70, (await System.GetOutboxAsync(after, NotificationChannel.SignalR)).BaseRankingScore);
    }

    [Fact]
    public async Task Registering_a_known_device_moves_it_to_the_new_user_and_never_reveals_its_token()
    {
        await using var api = System.CreateApi();
        var first = TestSystem.SignIn(api, "user-1");
        var second = TestSystem.SignIn(api, "user-2");
        var request = new RegisterDeviceRequest("super-secret-token", "Android");

        var response = await first.PostAsJsonAsync("/api/devices", request, Cancel);
        Assert.DoesNotContain("super-secret-token", await response.Content.ReadAsStringAsync(Cancel));
        (await first.PostAsJsonAsync("/api/devices", request, Cancel)).EnsureSuccessStatusCode();
        Assert.Single((await first.GetFromJsonAsync<List<DeviceResponse>>("/api/devices", Cancel))!);

        (await second.PostAsJsonAsync("/api/devices", request, Cancel)).EnsureSuccessStatusCode();
        Assert.Empty((await first.GetFromJsonAsync<List<DeviceResponse>>("/api/devices", Cancel))!);
        Assert.Single((await second.GetFromJsonAsync<List<DeviceResponse>>("/api/devices", Cancel))!);
    }

    [Fact]
    public async Task Health_and_API_documentation_are_available()
    {
        await using var api = System.CreateApi();
        var client = api.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live", Cancel)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/ready", Cancel)).StatusCode);
        var document = await client.GetStringAsync("/swagger/v1/swagger.json", Cancel);
        Assert.Contains("/api/admin/failed-messages/{id}/replay", document);
    }
}
