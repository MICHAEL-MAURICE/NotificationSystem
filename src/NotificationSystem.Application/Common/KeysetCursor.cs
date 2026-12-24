using System.Buffers.Text;
using System.Text;

namespace NotificationSystem.Application.Common;

/// <summary>
/// An opaque keyset position (CreatedAtUtc, Id). Unlike an offset it costs the same on every page, and it does not
/// skip or repeat items when new notifications arrive between requests.
/// </summary>
public readonly record struct KeysetCursor(DateTime CreatedAtUtc, Guid Id)
{
    public string Encode() => Base64Url.EncodeToString(Encoding.UTF8.GetBytes($"{CreatedAtUtc.Ticks}|{Id:N}"));

    public static KeysetCursor? Decode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        try
        {
            var parts = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(value)).Split('|');
            return new KeysetCursor(new DateTime(long.Parse(parts[0]), DateTimeKind.Utc), Guid.ParseExact(parts[1], "N"));
        }
        catch (Exception exception) when (exception is FormatException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            throw new RequestValidationException("cursor", "The cursor is not valid.");
        }
    }
}
