namespace NotificationSystem.LoadTests;

/// <summary><c>--name value</c> pairs. The defaults match docker-compose.yml.</summary>
public sealed class Arguments(string[] args)
{
    private readonly Dictionary<string, string> _values =
        args.Chunk(2).ToDictionary(pair => pair[0].TrimStart('-'), pair => pair.Length == 2 ? pair[1] : throw new ArgumentException($"{pair[0]} needs a value."));

    public string Text(string name, string fallback) => _values.GetValueOrDefault(name, fallback);

    public int Number(string name, int fallback) => _values.TryGetValue(name, out var value) ? int.Parse(value) : fallback;

    public int[] Numbers(string name, params int[] fallback) =>
        _values.TryGetValue(name, out var value) ? [.. value.Split(',').Select(int.Parse)] : fallback;

    public string Api => Text("api", "http://localhost:5080");

    public string Sql => Text("sql", "Server=localhost,1433;Database=NotificationSystem;User Id=sa;Password=Local_Dev_Passw0rd;TrustServerCertificate=True");

    public Uri Rabbit => new(Text("rabbit", "amqp://notifications:local-dev-password@localhost:5672/"));
}
