using System.Collections.Concurrent;
using System.Diagnostics;

namespace NotificationSystem.LoadTests;

/// <summary>A closed loop: every client sends its next request as soon as the previous one was answered.</summary>
public static class ApiScenario
{
    public static async Task RunAsync(Arguments arguments, Report report)
    {
        var seconds = arguments.Number("seconds", 10);
        using var api = new ApiClient(arguments.Api);
        await api.SignInAsync();
        await LoopAsync(api, 10, 8, 1); // warm-up, not measured

        var rows = new List<object[]>();
        foreach (var recipients in arguments.Numbers("recipients", 1))
        {
            foreach (var concurrency in arguments.Numbers("concurrency", 1, 4, 16))
            {
                var (latencies, errors, elapsed) = await LoopAsync(api, seconds, concurrency, recipients);
                rows.Add([concurrency, recipients, latencies.Count / elapsed, latencies.Percentile(50), latencies.Percentile(95), latencies.Percentile(99), errors]);
            }
        }

        report.Table(["Clients", "Recipients per request", "Requests/s", "p50 ms", "p95 ms", "p99 ms", "Errors"], rows);
    }

    private static async Task<(IReadOnlyCollection<double> Latencies, int Errors, double Seconds)> LoopAsync(
        ApiClient api, int seconds, int concurrency, int recipients)
    {
        var latencies = new ConcurrentBag<double>();
        var errors = 0;
        var clock = Stopwatch.StartNew();
        await Task.WhenAll(Enumerable.Range(0, concurrency).Select(async client =>
        {
            for (var i = 0; clock.Elapsed.TotalSeconds < seconds; i++)
            {
                var users = Enumerable.Range(0, recipients).Select(n => $"api-load-{client}-{n}").ToList();
                var started = Stopwatch.GetTimestamp();
                try
                {
                    await api.CreateAsync(ApiClient.Types[i % ApiClient.Types.Length], users);
                    latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                }
                catch (HttpRequestException)
                {
                    Interlocked.Increment(ref errors);
                }
            }
        }));
        return (latencies, errors, clock.Elapsed.TotalSeconds);
    }
}
