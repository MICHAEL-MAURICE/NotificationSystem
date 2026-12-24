using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using NotificationSystem.Contracts.Realtime;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.Realtime;

/// <summary>What the server may call on a client. The method name is <see cref="RealtimeContract.ReceiveNotification"/>.</summary>
public interface INotificationClient
{
    Task ReceiveNotification(NotificationPush notification);
}

/// <summary>
/// The connection point for signed-in users. It has no client-callable methods: clients only listen, and everything
/// they can change goes through the REST API.
/// </summary>
[Authorize]
public sealed class NotificationHub(ILogger<NotificationHub> logger) : Hub<INotificationClient>
{
    public override Task OnConnectedAsync()
    {
        logger.LogInformation("Connection {ConnectionId} opened", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogInformation("Connection {ConnectionId} closed", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// Groups connections by the token's subject, so <c>Clients.User(id)</c> reaches every tab and device of that user. The
/// identity comes from the validated token; a client cannot choose it.
/// </summary>
public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) => connection.User.FindFirst(JwtOptions.SubjectClaim)?.Value;
}
