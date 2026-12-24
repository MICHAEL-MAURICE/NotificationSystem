using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Application.Common;

namespace NotificationSystem.API;

/// <summary>Turns expected exceptions into RFC 9457 problem details. Unexpected ones become a 500 without details.</summary>
public sealed class ApiExceptionHandler(IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        ProblemDetails? problem = exception switch
        {
            RequestValidationException invalid => new HttpValidationProblemDetails(
                invalid.Errors.ToDictionary(error => error.Key, error => error.Value)) { Status = StatusCodes.Status400BadRequest },
            NotFoundException => Create(StatusCodes.Status404NotFound, "Not found", exception.Message),
            ConflictException => Create(StatusCodes.Status409Conflict, "Conflict", exception.Message),
            IdempotencyKeyReusedException => Create(StatusCodes.Status422UnprocessableEntity, "Idempotency key reused", exception.Message),
            _ => null,
        };
        if (problem is null)
        {
            return false;
        }

        context.Response.StatusCode = problem.Status!.Value;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem });
    }

    private static ProblemDetails Create(int status, string title, string detail) => new() { Status = status, Title = title, Detail = detail };
}
