using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Abstractions;

namespace NotificationSystem.Infrastructure.Faults;

public sealed class FaultInjectionOptions
{
    public const string SectionName = "FaultInjection";

    public FaultPoint CrashAt { get; set; } = FaultPoint.None;

    /// <summary>Created before crashing. While the file exists the process does not crash again after a restart.</summary>
    public string MarkerFile { get; set; } = "/tmp/fault-injected";
}

/// <summary>
/// Kills the process, without any clean-up, the first time it reaches a chosen point. Registered only outside
/// Production and only when <c>FaultInjection:CrashAt</c> is set.
/// </summary>
public sealed class CrashFaultInjector(IOptions<FaultInjectionOptions> options, ILogger<CrashFaultInjector> logger) : IFaultInjector
{
    public async ValueTask HitAsync(FaultPoint point, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (point != settings.CrashAt || File.Exists(settings.MarkerFile))
        {
            return;
        }

        await File.WriteAllTextAsync(settings.MarkerFile, point.ToString(), cancellationToken);
        logger.LogCritical("Fault injection: killing the process at {FaultPoint}", point);
        await Task.Delay(200, CancellationToken.None); // lets the log line reach the console
        Process.GetCurrentProcess().Kill();
        await Task.Delay(Timeout.Infinite, CancellationToken.None);
    }
}
