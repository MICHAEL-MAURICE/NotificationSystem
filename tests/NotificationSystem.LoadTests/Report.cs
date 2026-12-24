using System.Runtime.InteropServices;
using System.Text;

namespace NotificationSystem.LoadTests;

public sealed class Report
{
    private readonly StringBuilder _text = new();

    public Report(string[] args)
    {
        // Connection details stay out of the report.
        var shown = args.Where((_, i) => !IsConnection(args[i]) && (i == 0 || !IsConnection(args[i - 1])));
        Line($"Command: `{string.Join(' ', shown)}`  ");
        Line($"Date: {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC  ");
        Line($"Load generator: {Environment.ProcessorCount} logical CPUs ({CpuModel()}), "
            + $"{MemoryInGigabytes()} GB, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}");
        Line();
    }

    public void Line(string text = "")
    {
        Console.WriteLine(text);
        _text.AppendLine(text);
    }

    public void Table(string[] header, IEnumerable<object[]> rows)
    {
        Line($"| {string.Join(" | ", header)} |");
        Line($"|{string.Concat(Enumerable.Repeat("---|", header.Length))}");
        foreach (var row in rows)
        {
            Line($"| {string.Join(" | ", row.Select(Format))} |");
        }

        Line();
    }

    public async Task WriteAsync(string path)
    {
        if (path.Length > 0)
        {
            await File.WriteAllTextAsync(path, _text.ToString());
        }
    }

    private static string Format(object value) => value is double number ? number.ToString(number >= 100 ? "N0" : "N1") : value is int or long ? $"{value:N0}" : $"{value}";

    private static bool IsConnection(string argument) => argument is "--api" or "--sql" or "--rabbit" or "--output";

    private static string MemoryInGigabytes() => File.Exists("/proc/meminfo")
        ? $"{long.Parse(File.ReadLines("/proc/meminfo").First().Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) / 1048576.0:F0}"
        : "unknown";

    private static string CpuModel() => File.Exists("/proc/cpuinfo")
        ? File.ReadLines("/proc/cpuinfo").FirstOrDefault(line => line.StartsWith("model name", StringComparison.Ordinal))?.Split(':')[1].Trim() ?? "unknown"
        : "unknown";
}

public static class Statistics
{
    /// <summary>Nearest-rank percentile.</summary>
    public static double Percentile(this IReadOnlyCollection<double> values, double percentile) =>
        values.Count == 0 ? double.NaN : values.Order().ElementAt(Math.Max(0, (int)Math.Ceiling(percentile / 100 * values.Count) - 1));
}
