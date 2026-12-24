using System.Net.Http.Headers;
using System.Net.Http.Json;
using NotificationSystem.Contracts.Api;

namespace NotificationSystem.LoadTests;

/// <summary>Calls the public API as a producer and as ordinary users.</summary>
public sealed class ApiClient(string baseUrl) : IDisposable
{
    public static readonly string[] Types =
        ["SecurityAlert", "ImportantAnnouncement", "MentionCreated", "CommentCreated", "SystemNotification", "LikeReceived"];

    private static readonly Dictionary<string, string> Placeholders = new()
    {
        ["SenderName"] = "Load test", ["PostTitle"] = "Post", ["Location"] = "Cairo", ["DeviceName"] = "Laptop",
        ["Subject"] = "Subject", ["Message"] = "Message",
    };

    private readonly HttpClient _http = new() { BaseAddress = new Uri(baseUrl) };
    private string _producerToken = "";

    public async Task SignInAsync() => _producerToken = await GetTokenAsync("load-test", "producer");

    public async Task RegisterDeviceAsync(string userId, string deviceToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/devices");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetTokenAsync(userId));
        request.Content = JsonContent.Create(new RegisterDeviceRequest(deviceToken, "Android"));
        (await _http.SendAsync(request)).EnsureSuccessStatusCode();
    }

    public async Task<Guid> CreateAsync(string type, IReadOnlyList<string> recipients)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/notifications");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _producerToken);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        request.Content = JsonContent.Create(new CreateNotificationRequest(type, recipients, ["SignalR", "FCM"], "en", Placeholders));
        using var response = await _http.SendAsync(request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CreateNotificationResponse>())!.NotificationId;
    }

    private async Task<string> GetTokenAsync(string userId, params string[] roles)
    {
        using var response = await _http.PostAsJsonAsync("api/dev/token", new { userId, roles });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TokenReply>())!.AccessToken;
    }

    public void Dispose() => _http.Dispose();

    private sealed record TokenReply(string AccessToken);
}
