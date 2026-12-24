using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NotificationSystem.Domain.Common;

/// <summary>
/// Creates globally unique identifiers that also sort by creation time <b>in SQL Server</b>.
/// </summary>
/// <remarks>
/// <see cref="Guid.CreateVersion7()"/> puts the timestamp in the first bytes, but SQL Server compares
/// <c>uniqueidentifier</c> values starting from the last six bytes. A version 7 GUID is therefore effectively
/// random as a clustered key and causes page splits. Placing the millisecond timestamp in the last six bytes
/// keeps inserts at the end of the clustered index.
/// </remarks>
public static class SequentialGuid
{
    public static Guid Create(DateTimeOffset timestamp)
    {
        Span<byte> bytes = stackalloc byte[16];
        RandomNumberGenerator.Fill(bytes[..10]);

        Span<byte> milliseconds = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(milliseconds, timestamp.ToUnixTimeMilliseconds());
        milliseconds[2..].CopyTo(bytes[10..]);

        return new Guid(bytes);
    }

    public static Guid Create(TimeProvider clock) => Create(clock.GetUtcNow());
}
