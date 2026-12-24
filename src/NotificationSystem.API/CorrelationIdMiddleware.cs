using System.Text.RegularExpressions;
using Serilog.Context;

namespace NotificationSystem.API;

/// <summary>
/// Gives every request a correlation identifier that follows the notification through the outbox, RabbitMQ and the
/// consumers. A caller may supply its own in the X-Correlation-Id header.
/// </summary>
public sealed partial class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string HeaderName = "X-Correlation-Id";
    private static readonly object ItemKey = new();

    // Restrictive on purpose: the value is written to logs and message headers.
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex Valid();

    public async Task InvokeAsync(HttpContext context)
    {
        var supplied = context.Request.Headers[HeaderName].ToString();
        var correlationId = Valid().IsMatch(supplied) ? supplied : Guid.NewGuid().ToString("N");
        context.Items[ItemKey] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;

        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            await next(context);
        }
    }

    public static string Get(HttpContext context) => (string)context.Items[ItemKey]!;
}
