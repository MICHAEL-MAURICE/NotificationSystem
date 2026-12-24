using System.Text.Json;
using NotificationSystem.Contracts.Messaging;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Outbox;

public static class MessageSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static string Serialize(NotificationDeliveryMessage message) => JsonSerializer.Serialize(message, Options);

    public static byte[] SerializeToBytes(NotificationDeliveryMessage message) => JsonSerializer.SerializeToUtf8Bytes(message, Options);

    /// <summary>Used for payloads this system wrote itself.</summary>
    public static NotificationDeliveryMessage Deserialize(string payload) =>
        JsonSerializer.Deserialize<NotificationDeliveryMessage>(payload, Options)
        ?? throw new InvalidMessageContractException("The payload is empty.");

    /// <summary>Used by consumers. Anything that can never be processed raises <see cref="InvalidMessageContractException"/>.</summary>
    public static NotificationDeliveryMessage Parse(ReadOnlySpan<byte> body, NotificationChannel expectedChannel)
    {
        NotificationDeliveryMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<NotificationDeliveryMessage>(body, Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidMessageContractException($"The body is not a valid delivery message: {exception.Message}");
        }

        if (message is null || message.MessageId == Guid.Empty || message.DeliveryId == Guid.Empty || message.NotificationId == Guid.Empty)
        {
            throw new InvalidMessageContractException("A required identifier is missing.");
        }

        if (message.SchemaVersion is < 1 or > NotificationDeliveryMessage.CurrentSchemaVersion)
        {
            throw new InvalidMessageContractException($"Schema version {message.SchemaVersion} is not supported.");
        }

        if (!string.Equals(message.Channel, expectedChannel.ToString(), StringComparison.Ordinal))
        {
            throw new InvalidMessageContractException($"A message for channel '{message.Channel}' arrived on the {expectedChannel} queue.");
        }

        return message;
    }
}

/// <summary>The message can never succeed, however often it is retried.</summary>
public sealed class InvalidMessageContractException(string message) : Exception(message);
