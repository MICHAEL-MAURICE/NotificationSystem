using FluentValidation;
using Microsoft.EntityFrameworkCore;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Templates;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;

namespace NotificationSystem.Application.Configuration;

public sealed record GetTemplatesQuery(string? NotificationType, bool IncludeInactive);
public sealed record CreateTemplateCommand(CreateTemplateRequest Request);
public sealed record UpdateTemplateCommand(Guid Id, UpdateTemplateRequest Request);

public sealed class CreateTemplateValidator : AbstractValidator<CreateTemplateRequest>
{
    public CreateTemplateValidator()
    {
        RuleFor(request => request.NotificationType).NotEmpty();
        RuleFor(request => request.Channel).NotEmpty().MustBeChannel();
        RuleFor(request => request.Language).NotEmpty().MustBeLanguage();
        RuleFor(request => request.TitleTemplate).NotEmpty().MaximumLength(TemplateEngine.MaximumTitleLength);
        RuleFor(request => request.BodyTemplate).NotEmpty().MaximumLength(TemplateEngine.MaximumBodyLength);
        RuleFor(request => request.RequiredPlaceholders).NotNull()
            .Must((request, required) => TemplateText.DeclaresEveryPlaceholder(request.TitleTemplate, request.BodyTemplate, required))
            .WithMessage(TemplateText.UndeclaredMessage);
    }
}

public sealed class UpdateTemplateValidator : AbstractValidator<UpdateTemplateRequest>
{
    public UpdateTemplateValidator()
    {
        RuleFor(request => request.TitleTemplate).NotEmpty().MaximumLength(TemplateEngine.MaximumTitleLength);
        RuleFor(request => request.BodyTemplate).NotEmpty().MaximumLength(TemplateEngine.MaximumBodyLength);
        RuleFor(request => request.RequiredPlaceholders).NotNull()
            .Must((request, required) => TemplateText.DeclaresEveryPlaceholder(request.TitleTemplate, request.BodyTemplate, required))
            .WithMessage(TemplateText.UndeclaredMessage);
    }
}

internal static class TemplateText
{
    public const string UndeclaredMessage = "Every placeholder used in the title or body must be listed as required.";

    public static bool DeclaresEveryPlaceholder(string? title, string? body, IReadOnlyList<string>? required) =>
        required is null || TemplateEngine.FindPlaceholders(title ?? string.Empty, body ?? string.Empty).All(required.Contains);
}

public sealed class TemplateHandler(
    INotificationDbContext db,
    IValidator<CreateTemplateRequest> createValidator,
    IValidator<UpdateTemplateRequest> updateValidator,
    TimeProvider clock) :
    IQueryHandler<GetTemplatesQuery, IReadOnlyList<TemplateResponse>>,
    ICommandHandler<CreateTemplateCommand, TemplateResponse>,
    ICommandHandler<UpdateTemplateCommand, TemplateResponse>
{
    public async Task<IReadOnlyList<TemplateResponse>> HandleAsync(GetTemplatesQuery query, CancellationToken cancellationToken)
    {
        var templates = await db.NotificationTemplates.AsNoTracking().Include(template => template.NotificationType)
            .Where(template => (query.IncludeInactive || template.IsActive)
                && (query.NotificationType == null || template.NotificationType.Name == query.NotificationType))
            .OrderBy(template => template.NotificationType.Name).ThenBy(template => template.Channel)
            .ThenBy(template => template.Language).ThenByDescending(template => template.Version)
            .ToListAsync(cancellationToken);
        return [.. templates.Select(template => ToResponse(template, template.NotificationType.Name))];
    }

    public async Task<TemplateResponse> HandleAsync(CreateTemplateCommand command, CancellationToken cancellationToken)
    {
        await createValidator.EnsureValidAsync(command.Request, cancellationToken);
        var request = command.Request;
        ChannelNames.TryParse(request.Channel, out var channel);

        var type = await db.NotificationTypes.AsNoTracking().SingleOrDefaultAsync(type => type.Name == request.NotificationType, cancellationToken)
            ?? throw new RequestValidationException("notificationType", $"'{request.NotificationType}' does not exist.");
        if (!type.SupportedChannels.Supports(channel))
        {
            throw new RequestValidationException("channel", $"{type.Name} does not support {channel}.");
        }

        var template = NotificationTemplate.Create(
            SequentialGuid.Create(clock), type.Id, channel, request.Language, request.TitleTemplate, request.BodyTemplate,
            request.RequiredPlaceholders, version: 1, clock.GetUtcNow().UtcDateTime);
        db.NotificationTemplates.Add(template);
        await SaveAsync(cancellationToken);
        return ToResponse(template, type.Name);
    }

    /// <summary>Changed text becomes a new active version and the previous one is retired. Unchanged text only toggles the state.</summary>
    public async Task<TemplateResponse> HandleAsync(UpdateTemplateCommand command, CancellationToken cancellationToken)
    {
        await updateValidator.EnsureValidAsync(command.Request, cancellationToken);
        var request = command.Request;
        var now = clock.GetUtcNow().UtcDateTime;

        var current = await db.NotificationTemplates.Include(template => template.NotificationType)
            .SingleOrDefaultAsync(template => template.Id == command.Id, cancellationToken)
            ?? throw new NotFoundException("The template does not exist.");
        var family = await db.NotificationTemplates
            .Where(template => template.NotificationTypeId == current.NotificationTypeId && template.Channel == current.Channel
                && template.Language == current.Language)
            .ToListAsync(cancellationToken);

        var textChanged = current.TitleTemplate != request.TitleTemplate || current.BodyTemplate != request.BodyTemplate
            || !current.RequiredPlaceholders.ToHashSet().SetEquals(request.RequiredPlaceholders);
        var result = current;
        if (textChanged)
        {
            result = current.CreateNextVersion(
                SequentialGuid.Create(clock), request.TitleTemplate, request.BodyTemplate, request.RequiredPlaceholders,
                family.Max(template => template.Version) + 1, now);
            db.NotificationTemplates.Add(result);
        }

        result.SetActive(request.IsActive, now);
        if (request.IsActive)
        {
            foreach (var other in family.Where(template => template.IsActive && template.Id != result.Id))
            {
                other.SetActive(false, now);
            }
        }

        await SaveAsync(cancellationToken);
        return ToResponse(result, current.NotificationType.Name);
    }

    private async Task SaveAsync(CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            throw new ConflictException("An active template already exists for this type, channel and language. Update that one instead.");
        }
    }

    private static TemplateResponse ToResponse(NotificationTemplate template, string typeName) => new(
        template.Id, typeName, template.Channel.ToString(), template.Language, template.TitleTemplate, template.BodyTemplate,
        template.RequiredPlaceholders, template.Version, template.IsActive, template.CreatedAtUtc, template.UpdatedAtUtc);
}
