namespace NotificationSystem.Application.Common;

/// <summary>The request is invalid. Becomes HTTP 400 with per-field details.</summary>
public sealed class RequestValidationException(IReadOnlyDictionary<string, string[]> errors)
    : Exception("The request is invalid.")
{
    public RequestValidationException(string field, string error)
        : this(new Dictionary<string, string[]> { [field] = [error] }) { }

    public IReadOnlyDictionary<string, string[]> Errors { get; } = errors;
}

/// <summary>The resource does not exist, or the caller may not know that it does. Becomes HTTP 404.</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>The request conflicts with the current state. Becomes HTTP 409.</summary>
public sealed class ConflictException(string message) : Exception(message);

/// <summary>An idempotency key was reused for a different request. Becomes HTTP 422.</summary>
public sealed class IdempotencyKeyReusedException()
    : Exception("The idempotency key was already used with a different request body.");
