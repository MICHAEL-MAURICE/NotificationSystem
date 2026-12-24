namespace NotificationSystem.Application.Abstractions;

/// <summary>Changes state. One handler per use case, injected directly: no mediator library is involved.</summary>
public interface ICommandHandler<in TCommand, TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken cancellationToken);
}

/// <summary>Reads state without tracking entities.</summary>
public interface IQueryHandler<in TQuery, TResult>
{
    Task<TResult> HandleAsync(TQuery query, CancellationToken cancellationToken);
}
