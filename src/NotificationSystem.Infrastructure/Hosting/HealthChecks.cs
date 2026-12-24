using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NotificationSystem.Infrastructure.Messaging;
using NotificationSystem.Infrastructure.Persistence;

namespace NotificationSystem.Infrastructure.Hosting;

public static class HealthChecks
{
    private const string ReadyTag = "ready";

    /// <summary>
    /// Liveness has no dependencies: restarting this process would not repair a database. Readiness reports whether the
    /// process can do its job now.
    /// </summary>
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains(ReadyTag),
            ResponseWriter = (context, report) => context.Response.WriteAsJsonAsync(new
            {
                status = report.Status.ToString(),
                checks = report.Entries.ToDictionary(entry => entry.Key, entry => entry.Value.Status.ToString()),
            }),
        }).AllowAnonymous();
        return endpoints;
    }

    public static IHealthChecksBuilder AddSqlServerReadiness(this IHealthChecksBuilder builder) =>
        builder.AddCheck<SqlServerCheck>("sqlserver", tags: [ReadyTag], timeout: TimeSpan.FromSeconds(5));

    public static IHealthChecksBuilder AddRabbitMqReadiness(this IHealthChecksBuilder builder) =>
        builder.AddCheck<RabbitMqCheck>("rabbitmq", tags: [ReadyTag], timeout: TimeSpan.FromSeconds(6));

    public static IHealthChecksBuilder AddConsumerReadiness(this IHealthChecksBuilder builder) =>
        builder.AddCheck<ConsumerCheck>("consumer", tags: [ReadyTag]);

    private sealed class SqlServerCheck(NotificationDbContext db) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            await db.Database.CanConnectAsync(cancellationToken) ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy();
    }

    private sealed class RabbitMqCheck(RabbitMqConnection connection) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
        {
            try
            {
                await connection.GetAsync(cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (Exception exception)
            {
                return HealthCheckResult.Unhealthy(exception.Message);
            }
        }
    }

    private sealed class ConsumerCheck(IEnumerable<Microsoft.Extensions.Hosting.IHostedService> services) : IHealthCheck
    {
        public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
            Task.FromResult(services.OfType<RabbitMqDeliveryConsumer>().All(consumer => consumer.IsConsuming)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The consumer is not subscribed to its queue."));
    }
}
