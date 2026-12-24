using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Ranking;

namespace NotificationSystem.Application.Configuration;

public sealed record GetNotificationTypesQuery;
public sealed record CreateNotificationTypeCommand(CreateNotificationTypeRequest Request);
public sealed record UpdateNotificationTypeCommand(Guid Id, UpdateNotificationTypeRequest Request);
public sealed record UpdateRankingCommand(Guid Id, UpdateRankingRequest Request, string ChangedBy);

public sealed class CreateNotificationTypeValidator : AbstractValidator<CreateNotificationTypeRequest>
{
    public CreateNotificationTypeValidator()
    {
        RuleFor(request => request.Name).NotEmpty().MaximumLength(100).Matches("^[A-Za-z][A-Za-z0-9]*$")
            .WithMessage("Use letters and digits only, starting with a letter.");
        RuleFor(request => request.Description).NotNull().MaximumLength(500);
        RuleFor(request => request.SupportedChannels).NotEmpty();
        RuleForEach(request => request.SupportedChannels).MustBeChannel();
        RuleFor(request => request.BaseRankingScore).InclusiveBetween(RankingLimits.MinimumScore, RankingLimits.MaximumScore);
    }
}

public sealed class UpdateNotificationTypeValidator : AbstractValidator<UpdateNotificationTypeRequest>
{
    public UpdateNotificationTypeValidator()
    {
        RuleFor(request => request.Description).NotNull().MaximumLength(500);
        RuleFor(request => request.SupportedChannels).NotEmpty();
        RuleForEach(request => request.SupportedChannels).MustBeChannel();
    }
}

public sealed class UpdateRankingValidator : AbstractValidator<UpdateRankingRequest>
{
    public UpdateRankingValidator() =>
        RuleFor(request => request.BaseRankingScore).InclusiveBetween(RankingLimits.MinimumScore, RankingLimits.MaximumScore);
}

public sealed class NotificationTypeHandler(
    INotificationDbContext db,
    IValidator<CreateNotificationTypeRequest> createValidator,
    IValidator<UpdateNotificationTypeRequest> updateValidator,
    IValidator<UpdateRankingRequest> rankingValidator,
    TimeProvider clock,
    ILogger<NotificationTypeHandler> logger) :
    IQueryHandler<GetNotificationTypesQuery, IReadOnlyList<NotificationTypeResponse>>,
    ICommandHandler<CreateNotificationTypeCommand, NotificationTypeResponse>,
    ICommandHandler<UpdateNotificationTypeCommand, NotificationTypeResponse>,
    ICommandHandler<UpdateRankingCommand, NotificationTypeResponse>
{
    public async Task<IReadOnlyList<NotificationTypeResponse>> HandleAsync(GetNotificationTypesQuery query, CancellationToken cancellationToken)
    {
        var types = await db.NotificationTypes.AsNoTracking().OrderBy(type => type.Name).ToListAsync(cancellationToken);
        return [.. types.Select(ToResponse)];
    }

    public async Task<NotificationTypeResponse> HandleAsync(CreateNotificationTypeCommand command, CancellationToken cancellationToken)
    {
        await createValidator.EnsureValidAsync(command.Request, cancellationToken);
        var request = command.Request;
        var type = NotificationType.Create(
            SequentialGuid.Create(clock), request.Name, request.Description, ChannelNames.ParseSet(request.SupportedChannels),
            request.BaseRankingScore, clock.GetUtcNow().UtcDateTime);
        db.NotificationTypes.Add(type);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            throw new ConflictException($"A notification type named '{request.Name}' already exists.");
        }

        return ToResponse(type);
    }

    public async Task<NotificationTypeResponse> HandleAsync(UpdateNotificationTypeCommand command, CancellationToken cancellationToken)
    {
        await updateValidator.EnsureValidAsync(command.Request, cancellationToken);
        var type = await FindAsync(command.Id, cancellationToken);
        type.Update(
            command.Request.Description, ChannelNames.ParseSet(command.Request.SupportedChannels), command.Request.IsActive,
            clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        return ToResponse(type);
    }

    public async Task<NotificationTypeResponse> HandleAsync(UpdateRankingCommand command, CancellationToken cancellationToken)
    {
        await rankingValidator.EnsureValidAsync(command.Request, cancellationToken);
        var type = await FindAsync(command.Id, cancellationToken);
        var previous = type.BaseRankingScore;
        type.SetBaseRankingScore(command.Request.BaseRankingScore, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Base ranking score of {NotificationType} changed from {PreviousScore} to {NewScore} by {ChangedBy}",
            type.Name, previous, type.BaseRankingScore, command.ChangedBy);
        return ToResponse(type);
    }

    private async Task<NotificationType> FindAsync(Guid id, CancellationToken cancellationToken) =>
        await db.NotificationTypes.SingleOrDefaultAsync(type => type.Id == id, cancellationToken)
        ?? throw new NotFoundException("The notification type does not exist.");

    private static NotificationTypeResponse ToResponse(NotificationType type) => new(
        type.Id, type.Name, type.Description, [.. type.SupportedChannels.ToList().Select(channel => channel.ToString())],
        type.BaseRankingScore, type.IsActive, type.CreatedAtUtc, type.UpdatedAtUtc);
}
