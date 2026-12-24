namespace NotificationSystem.IntegrationTests;

/// <summary>Gives each test its own system.</summary>
public abstract class SystemTest(Containers containers) : IAsyncLifetime
{
    protected const string SignalR = "SignalR";
    protected const string Fcm = "FCM";

    protected TestSystem System { get; private set; } = null!;

    protected static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => System = await TestSystem.CreateAsync(containers);

    public async ValueTask DisposeAsync()
    {
        await System.DisposeAsync();
        GC.SuppressFinalize(this);
    }
}
