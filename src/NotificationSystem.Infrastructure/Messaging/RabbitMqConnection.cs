using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace NotificationSystem.Infrastructure.Messaging;

/// <summary>
/// One shared connection per process, opened on demand and replaced when it breaks.
/// </summary>
/// <remarks>
/// The client's automatic recovery is switched off. It revives connections but not channels closed by a channel error,
/// and it hides the moment when unacknowledged deliveries become invalid. Here publishers and consumers notice the
/// closed channel and build a new one, which covers both cases with one mechanism.
/// </remarks>
public sealed class RabbitMqConnection(
    IOptions<RabbitMqOptions> options, IHostEnvironment environment, ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    public bool IsOpen => _connection is { IsOpen: true };

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true } current)
        {
            return current;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true } opened)
            {
                return opened;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            var settings = options.Value;
            var factory = new ConnectionFactory
            {
                HostName = settings.HostName,
                Port = settings.Port,
                VirtualHost = settings.VirtualHost,
                UserName = settings.UserName,
                Password = settings.Password,
                Ssl = new SslOption(settings.HostName, enabled: settings.UseTls),
                AutomaticRecoveryEnabled = false,
                TopologyRecoveryEnabled = false,
                RequestedHeartbeat = TimeSpan.FromSeconds(15),
                RequestedConnectionTimeout = TimeSpan.FromSeconds(5),
                ClientProvidedName = $"{environment.ApplicationName}@{Environment.MachineName}",
            };

            _connection = await factory.CreateConnectionAsync(cancellationToken);
            _connection.ConnectionShutdownAsync += (_, reason) =>
            {
                logger.LogWarning("RabbitMQ connection closed: {ReplyCode} {ReplyText}", reason.ReplyCode, reason.ReplyText);
                return Task.CompletedTask;
            };
            logger.LogInformation("Connected to RabbitMQ at {HostName}:{Port}", settings.HostName, settings.Port);
            return _connection;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        _gate.Dispose();
    }
}
