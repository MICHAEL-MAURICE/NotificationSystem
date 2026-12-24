using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NotificationSystem.API;
using NotificationSystem.Application;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Notifications;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Devices;
using NotificationSystem.Domain.Messaging;
using NotificationSystem.Domain.Notifications;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Messaging;
using NotificationSystem.Infrastructure.Persistence;
using NotificationSystem.Infrastructure.Security;
using NotificationSystem.Realtime;
using RabbitMQ.Client;

namespace NotificationSystem.IntegrationTests;

/// <summary>A complete, isolated notification system: its own database and RabbitMQ virtual host.</summary>
public sealed class TestSystem : IAsyncDisposable
{
    private const string SigningKey = "integration-test-signing-key-0123456789";
    private readonly List<IAsyncDisposable> _hosts = [];
    private readonly Dictionary<string, string?> _settings;
    private readonly string _name;

    private TestSystem(Containers containers, string name)
    {
        Containers = containers;
        _name = name;
        _settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:NotificationDb"] =
                new SqlConnectionStringBuilder(containers.SqlConnectionString) { InitialCatalog = name }.ConnectionString,
            ["RabbitMq:HostName"] = containers.RabbitHost,
            ["RabbitMq:Port"] = containers.RabbitPort.ToString(),
            ["RabbitMq:UserName"] = "test",
            ["RabbitMq:Password"] = "test",
            ["RabbitMq:VirtualHost"] = name,
            ["RabbitMq:RetryTiersSeconds:0"] = "1",
            ["RabbitMq:RetryTiersSeconds:1"] = "5",
            ["RabbitMq:ShutdownTimeoutSeconds"] = "5",
            ["Delivery:MaximumAttempts"] = "3",
            ["Delivery:RetryBaseDelaySeconds"] = "0.2",
            ["Delivery:LeaseSeconds"] = "3",
            ["Delivery:ProviderTimeoutSeconds"] = "2",
            ["Outbox:RetryBaseDelaySeconds"] = "0.1",
            ["Fcm:FakeLatencyMilliseconds"] = "0",
            ["Authentication:SigningKey"] = SigningKey,
            ["Authentication:EnableDevelopmentTokens"] = "true",
        };
    }

    public Containers Containers { get; }

    public static async Task<TestSystem> CreateAsync(Containers containers)
    {
        var system = new TestSystem(containers, $"t{Guid.NewGuid():N}"[..12]);
        await containers.CreateVirtualHostAsync(system._name);
        await using var db = system.CreateDbContext();
        await new DatabaseInitializer(db, TimeProvider.System, LoggerFactory.Create(_ => { }).CreateLogger<DatabaseInitializer>())
            .InitializeAsync(CancellationToken.None);
        return system;
    }

    public NotificationDbContext CreateDbContext() => new(new DbContextOptionsBuilder<NotificationDbContext>()
        .UseSqlServer(_settings["ConnectionStrings:NotificationDb"], sql => sql.EnableRetryOnFailure()).Options);

    /// <summary>Builds the services of one process. Several can be created to imitate several instances.</summary>
    public IHost CreateHost(Action<IServiceCollection, IConfiguration> configure, params (string Key, string Value)[] overrides)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Development", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(_settings);
        builder.Configuration.AddInMemoryCollection(overrides.ToDictionary(pair => pair.Key, pair => (string?)pair.Value));
        builder.Services.AddLogging();
        builder.Services.AddApplication(builder.Configuration);
        builder.Services.AddPersistence(builder.Configuration);
        builder.Services.AddRabbitMq(builder.Configuration);
        configure(builder.Services, builder.Configuration);
        var host = builder.Build();
        _hosts.Add((IAsyncDisposable)host);
        return host;
    }

    public IHost CreatePublisher(Action<IServiceCollection>? customize = null, params (string Key, string Value)[] overrides) => CreateHost(
        (services, configuration) =>
        {
            services.AddOutboxDispatching(configuration);
            customize?.Invoke(services);
        }, overrides);

    public async Task<IHost> StartFcmWorkerAsync(Action<IServiceCollection>? customize = null, params (string Key, string Value)[] overrides)
    {
        var host = CreateFcmWorker(consume: true, customize, overrides);
        await host.StartAsync();
        return host;
    }

    public IHost CreateFcmWorker(bool consume, Action<IServiceCollection>? customize = null, params (string Key, string Value)[] overrides) => CreateHost(
        (services, configuration) =>
        {
            services.AddPushProvider(configuration);
            services.AddDeliveryProcessing<FcmDeliveryHandler>(configuration);
            if (consume)
            {
                services.AddDeliveryConsumer(NotificationChannel.FCM);
            }

            customize?.Invoke(services);
        }, overrides);

    /// <summary>A SignalR-queue consumer whose hub is replaced by a recording handler.</summary>
    public async Task<(IHost Host, RecordingHandler Handler)> StartRecordingConsumerAsync(params (string Key, string Value)[] overrides)
    {
        var handler = new RecordingHandler();
        var host = CreateHost(
            (services, configuration) =>
            {
                services.AddDeliveryProcessing<RecordingHandler>(configuration);
                services.Replace(ServiceDescriptor.Singleton<IChannelDeliveryHandler>(handler));
                services.AddDeliveryConsumer(NotificationChannel.SignalR);
            }, overrides);
        await host.StartAsync();
        return (host, handler);
    }

    public WebApplicationFactory<ApiAssembly> CreateApi() => Track(new Factory<ApiAssembly>(_settings));

    public WebApplicationFactory<RealtimeAssembly> CreateRealtime() => Track(new Factory<RealtimeAssembly>(_settings));

    public static string CreateToken(string userId, params string[] roles) =>
        DevelopmentTokens.Create(new JwtOptions { SigningKey = SigningKey }, userId, roles);

    public static HttpClient SignIn(WebApplicationFactory<ApiAssembly> api, string userId, params string[] roles)
    {
        var client = api.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", CreateToken(userId, roles));
        return client;
    }

    /// <summary>Creates a notification through the real use case, without HTTP.</summary>
    public async Task<Guid> CreateNotificationAsync(string type, string userId, params string[] channels)
    {
        await using var scope = _creation.Value.Services.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<ICommandHandler<CreateNotificationCommand, CreateNotificationResponse>>();
        var placeholders = new Dictionary<string, string>
        {
            ["SenderName"] = "Michael", ["PostTitle"] = "Distributed Systems", ["Location"] = "Cairo", ["DeviceName"] = "Laptop",
            ["Subject"] = "Subject", ["Message"] = "Message",
        };
        var response = await handler.HandleAsync(
            new CreateNotificationCommand(new CreateNotificationRequest(type, [userId], channels, "en", placeholders), "tests", null, "correlation"),
            CancellationToken.None);
        return response.NotificationId;
    }

    private Lazy<IHost> _creation => field ??= new Lazy<IHost>(() => CreateHost((_, _) => { }));

    public async Task<Guid> RegisterDeviceAsync(string userId, string token)
    {
        await using var db = CreateDbContext();
        var device = Device.Register(SequentialGuid.Create(TimeProvider.System), userId, token, DevicePlatform.Android, DateTime.UtcNow);
        db.Devices.Add(device);
        await db.SaveChangesAsync();
        return device.Id;
    }

    /// <summary>Makes waiting messages look older, as if they had been in the outbox for this long.</summary>
    public async Task SetOutboxAgeAsync(Guid notificationId, TimeSpan age)
    {
        await using var db = CreateDbContext();
        var created = DateTime.UtcNow - age;
        await db.OutboxMessages.Where(message => message.NotificationId == notificationId)
            .ExecuteUpdateAsync(set => set.SetProperty(message => message.CreatedAtUtc, created));
    }

    public async Task<OutboxMessage> GetOutboxAsync(Guid notificationId, NotificationChannel channel)
    {
        await using var db = CreateDbContext();
        return await db.OutboxMessages.AsNoTracking().SingleAsync(row => row.NotificationId == notificationId && row.Channel == channel);
    }

    public async Task<NotificationDelivery> GetDeliveryAsync(Guid notificationId, NotificationChannel channel)
    {
        await using var db = CreateDbContext();
        return await db.NotificationDeliveries.AsNoTracking().OrderByDescending(row => row.Sequence)
            .FirstAsync(row => row.NotificationId == notificationId && row.Channel == channel);
    }

    public async Task<NotificationDelivery> WaitForStatusAsync(
        Guid notificationId, NotificationChannel channel, DeliveryStatus status, int timeoutSeconds = 30)
    {
        NotificationDelivery? delivery = null;
        await Eventually(
            async () => (delivery = await GetDeliveryAsync(notificationId, channel)).Status == status,
            () => $"{channel} delivery is {delivery?.Status} ({delivery?.LastErrorCode}), expected {status}", timeoutSeconds);
        return delivery!;
    }

    public static async Task<DispatchResult> DispatchAsync(IHost publisher, string worker = "worker-1")
    {
        await using var scope = publisher.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<OutboxDispatcher>().DispatchBatchAsync(worker, CancellationToken.None);
    }

    public Task DropRabbitConnectionsAsync() => Containers.DropConnectionsAsync(_name);

    public static string QueueName(NotificationChannel channel) => new RabbitMqOptions().For(channel).Queue;

    public static string DeadLetterQueueName(NotificationChannel channel) => new RabbitMqOptions().For(channel).DeadLetterQueue;

    /// <summary>An independent connection for inspecting queues.</summary>
    public async Task<IChannel> OpenChannelAsync()
    {
        var factory = new ConnectionFactory
        {
            HostName = Containers.RabbitHost, Port = Containers.RabbitPort, VirtualHost = _name, UserName = "test", Password = "test",
            AutomaticRecoveryEnabled = false,
        };
        var connection = await factory.CreateConnectionAsync();
        _hosts.Add(connection);
        var channel = await connection.CreateChannelAsync();
        await new RabbitMqTopology(Microsoft.Extensions.Options.Options.Create(new RabbitMqOptions())).DeclareAsync(channel, CancellationToken.None);
        return channel;
    }

    public static async Task Eventually(Func<Task<bool>> condition, Func<string>? describe = null, int timeoutSeconds = 30)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail($"Timed out: {describe?.Invoke() ?? "the condition never became true"}");
            }

            await Task.Delay(50);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in Enumerable.Reverse(_hosts))
        {
            if (host is IHost running)
            {
                await running.StopAsync();
            }

            await host.DisposeAsync();
        }

        await using var db = CreateDbContext();
        SqlConnection.ClearAllPools();
        await db.Database.EnsureDeletedAsync();
    }

    private T Track<T>(T host) where T : IAsyncDisposable
    {
        _hosts.Add(host);
        return host;
    }

    private sealed class Factory<T>(Dictionary<string, string?> settings) : WebApplicationFactory<T> where T : class
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }
        }
    }
}

/// <summary>Records deliveries and lets a test decide their results.</summary>
public sealed class RecordingHandler : IChannelDeliveryHandler
{
    private readonly Lock _lock = new();
    private readonly List<DeliveryContext> _deliveries = [];

    public NotificationChannel Channel => NotificationChannel.SignalR;

    public Func<DeliveryContext, CancellationToken, Task<ChannelDeliveryResult>> OnDeliver { get; set; } =
        (_, _) => Task.FromResult(ChannelDeliveryResult.Success(DeliveryStatus.Dispatched));

    public IReadOnlyList<DeliveryContext> Deliveries
    {
        get
        {
            lock (_lock)
            {
                return [.. _deliveries];
            }
        }
    }

    public Task<ChannelDeliveryResult> DeliverAsync(DeliveryContext context, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            _deliveries.Add(context);
        }

        return OnDeliver(context, cancellationToken);
    }
}

/// <summary>Stops an operation at a chosen point, leaving the database as a killed process would.</summary>
public sealed class SimulatedCrash(FaultPoint crashAt) : IFaultInjector
{
    public sealed class CrashException : Exception;

    private int _remaining = 1;

    public ValueTask HitAsync(FaultPoint point, CancellationToken cancellationToken) =>
        point == crashAt && Interlocked.Exchange(ref _remaining, 0) == 1 ? throw new CrashException() : ValueTask.CompletedTask;
}
