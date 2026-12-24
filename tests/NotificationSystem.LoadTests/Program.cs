using System.Globalization;
using NotificationSystem.LoadTests;

// Each command prints a Markdown report. The meaning of every number is explained in docs/22-Performance-and-Scalability.md.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var commands = new Dictionary<string, (string Description, Func<Arguments, Report, Task> Run)>
{
    ["api"] = ("API response time and creation throughput. Options: --seconds 10 --concurrency 1,4,16 --recipients 1", ApiScenario.RunAsync),
    ["claim"] = ("Claim query latency for growing backlogs, compared with a naive query. Options: --sizes 10000,100000,500000 --batch 100", ClaimScenario.RunAsync),
    ["publish"] = ("Outbox to RabbitMQ throughput with several publishers. Options: --messages 20000 --publishers 1,2,4 --batch 100", PublishScenario.RunAsync),
    ["e2e"] = ("Complete deliveries with mixed priorities. Options: --notifications 2000 --rate 0 --recipients 1 --devices 1 --concurrency 16 --duplicates 0", EndToEndScenario.RunAsync),
    ["priority"] = ("How RabbitMQ orders priorities: backlog, prefetch and starvation, for classic and quorum queues.", PriorityScenario.RunAsync),
};

if (args.Length == 0 || !commands.TryGetValue(args[0], out var command))
{
    Console.WriteLine("Usage: dotnet run -c Release --project tests/NotificationSystem.LoadTests -- <command> [options] [--output file.md]\n");
    foreach (var (name, (description, _)) in commands)
    {
        Console.WriteLine($"  {name,-9} {description}");
    }

    Console.WriteLine("\nConnections: --api URL  --sql CONNECTION_STRING  --rabbit amqp://user:password@host:port/");
    return 2;
}

var arguments = new Arguments(args[1..]);
var report = new Report(args);
await command.Run(arguments, report);
await report.WriteAsync(arguments.Text("output", ""));
return 0;
