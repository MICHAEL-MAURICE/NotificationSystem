namespace NotificationSystem.Domain.Common;

public static class Truncation
{
    public const int ErrorLength = 1000;

    public static string? Error(string? value) => To(value, ErrorLength);

    public static string? To(string? value, int length) => value is null || value.Length <= length ? value : value[..length];
}
