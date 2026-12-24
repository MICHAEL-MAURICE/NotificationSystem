using System.Reflection;
using NetArchTest.Rules;
using NotificationSystem.API;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Notifications;
using NotificationSystem.Infrastructure.Persistence;
using NotificationSystem.Realtime;
using NotificationSystem.Workers.FCM;
using NotificationSystem.Workers.Outbox;
using Xunit;

namespace NotificationSystem.ArchitectureTests;

public sealed class LayerTests
{
    private static readonly Assembly Domain = typeof(NotificationMessage).Assembly;
    private static readonly Assembly Contracts = typeof(NotificationDeliveryMessage).Assembly;
    private static readonly Assembly Application = typeof(INotificationDbContext).Assembly;
    private static readonly Assembly Infrastructure = typeof(NotificationDbContext).Assembly;
    private static readonly Assembly[] Hosts =
        [typeof(ApiAssembly).Assembly, typeof(RealtimeAssembly).Assembly, typeof(OutboxWorkerAssembly).Assembly, typeof(FcmWorkerAssembly).Assembly];

    [Fact]
    public void Domain_depends_on_nothing_but_the_runtime() =>
        Assert.All(Domain.GetReferencedAssemblies(), reference => Assert.StartsWith("System", reference.Name));

    [Fact]
    public void Contracts_depend_on_nothing_but_the_runtime() =>
        Assert.All(Contracts.GetReferencedAssemblies(), reference => Assert.StartsWith("System", reference.Name));

    [Fact]
    public void Application_does_not_know_any_concrete_infrastructure() => AssertNoDependency(
        Application,
        "NotificationSystem.Infrastructure", "NotificationSystem.API", "NotificationSystem.Realtime", "NotificationSystem.Workers",
        "Microsoft.Data.SqlClient", "Microsoft.EntityFrameworkCore.SqlServer", "RabbitMQ.Client", "FirebaseAdmin",
        "Microsoft.AspNetCore.SignalR", "Serilog", "OpenTelemetry");

    [Fact]
    public void Infrastructure_does_not_know_the_hosts() => AssertNoDependency(
        Infrastructure, "NotificationSystem.API", "NotificationSystem.Realtime", "NotificationSystem.Workers");

    [Fact]
    public void Hosts_do_not_depend_on_each_other() => Assert.All(Hosts, host => Assert.DoesNotContain(
        host.GetReferencedAssemblies(), reference => Hosts.Any(other => other != host && other.GetName().Name == reference.Name)));

    [Fact]
    public void Only_infrastructure_talks_to_RabbitMQ_and_Firebase() =>
        Assert.All(Hosts, host => AssertNoDependency(host, "RabbitMQ.Client", "FirebaseAdmin"));

    [Fact]
    public void Entities_cannot_be_modified_from_outside()
    {
        var writable = Domain.GetTypes()
            .Where(type => type is { IsClass: true, IsPublic: true } && type.GetProperty("Id") is not null)
            .SelectMany(type => type.GetProperties()).Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}");

        Assert.Empty(writable);
    }

    [Fact]
    public void Email_and_SMS_do_not_exist()
    {
        var names = Hosts.Concat([Domain, Contracts, Application, Infrastructure]).SelectMany(assembly => assembly.GetTypes())
            .Select(type => type.Name).Where(name => name.Contains("Email", StringComparison.OrdinalIgnoreCase)
                || name.Contains("Sms", StringComparison.OrdinalIgnoreCase) || name.Contains("Smtp", StringComparison.OrdinalIgnoreCase));

        Assert.Empty(names);
    }

    private static void AssertNoDependency(Assembly assembly, params string[] forbidden)
    {
        var result = Types.InAssembly(assembly).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
        Assert.True(result.IsSuccessful, $"{assembly.GetName().Name}: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}
