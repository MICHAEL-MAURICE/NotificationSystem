global using Xunit;
using NotificationSystem.IntegrationTests;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(Containers))]

namespace NotificationSystem.IntegrationTests;

/// <summary>
/// One SQL Server and one RabbitMQ for the whole run, in the same versions as docker-compose.yml. Every test gets
/// its own database and its own virtual host, so classes can run in parallel.
/// </summary>
public sealed class Containers : IAsyncLifetime
{
    private readonly MsSqlContainer _sql = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4.3.9-management")
        .WithUsername("test").WithPassword("test").WithPortBinding(15672, assignRandomHostPort: true).Build();
    private HttpClient _management = null!;

    public string SqlConnectionString => _sql.GetConnectionString();
    public string RabbitHost => _rabbit.Hostname;
    public int RabbitPort => _rabbit.GetMappedPublicPort(5672);

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sql.StartAsync(), _rabbit.StartAsync());
        _management = new HttpClient { BaseAddress = new Uri($"http://{RabbitHost}:{_rabbit.GetMappedPublicPort(15672)}") };
        _management.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String("test:test"u8));
        await TestSystem.Eventually(async () =>
        {
            try
            {
                return (await _management.GetAsync("/api/overview")).IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                return false; // the management plugin starts after the broker
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        _management?.Dispose();
        await _sql.DisposeAsync();
        await _rabbit.DisposeAsync();
    }

    public async Task CreateVirtualHostAsync(string name) =>
        (await _management.PutAsync($"/api/vhosts/{name}", null)).EnsureSuccessStatusCode();

    /// <summary>Closes the virtual host's connections, which is what a broker restart or a network failure looks like to a client.</summary>
    public Task DropConnectionsAsync(string virtualHost) =>
        _rabbit.ExecAsync(["rabbitmqctl", "close_all_connections", "--vhost", virtualHost, "integration test"]);
}
