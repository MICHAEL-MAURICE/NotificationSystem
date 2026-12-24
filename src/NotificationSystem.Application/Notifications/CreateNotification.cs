using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Common;
using NotificationSystem.Application.Diagnostics;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Application.Templates;
using NotificationSystem.Contracts.Api;
using NotificationSystem.Domain.Common;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Domain.Notifications;

namespace NotificationSystem.Application.Notifications;

public sealed record CreateNotificationCommand(
    CreateNotificationRequest Request, string CallerId, string? IdempotencyKey, string CorrelationId);

public sealed class CreateNotificationValidator : AbstractValidator<CreateNotificationCommand>
{
    public const int MaximumRecipients = 1000;

    public CreateNotificationValidator()
    {
        RuleFor(command => command.IdempotencyKey).MaximumLength(100).OverridePropertyName("Idempotency-Key");
        RuleFor(command => command.CorrelationId).NotEmpty().MaximumLength(64);

        RuleFor(command => command.Request).NotNull().ChildRules(request =>
        {
            request.RuleFor(r => r.NotificationType).NotEmpty().MaximumLength(100);
            request.RuleFor(r => r.RecipientIds).NotEmpty()
                .Must(ids => ids is null || ids.Count <= MaximumRecipients)
                .WithMessage($"At most {MaximumRecipients} recipients are allowed per request.");
            request.RuleForEach(r => r.RecipientIds).NotEmpty().MaximumLength(100);
            request.RuleFor(r => r.Channels).NotEmpty();
            request.RuleForEach(r => r.Channels).MustBeChannel();
            request.RuleFor(r => r.Language!).MustBeLanguage().When(r => !string.IsNullOrWhiteSpace(r.Language));
            request.RuleFor(r => r.Placeholders)
                .Must(values => values is null || values.All(pair => pair.Key.Length <= 50 && (pair.Value?.Length ?? 0) <= 1000))
                .WithMessage("Placeholder names are limited to 50 characters and values to 1000.");
        }).OverridePropertyName(string.Empty);
    }
}

/// <summary>
/// Creates a notification. Everything a later step needs is written in a single transaction: the notification, its
/// rendered text, one inbox entry per recipient, one delivery per recipient and channel, and one outbox message per
/// delivery. Nothing here talks to RabbitMQ, SignalR or Firebase.
/// </summary>
public sealed class CreateNotificationHandler(
    INotificationDbContext db, IValidator<CreateNotificationCommand> validator, TimeProvider clock, ILogger<CreateNotificationHandler> logger)
    : ICommandHandler<CreateNotificationCommand, CreateNotificationResponse>
{
    public async Task<CreateNotificationResponse> HandleAsync(CreateNotificationCommand command, CancellationToken cancellationToken)
    {
        await validator.EnsureValidAsync(command, cancellationToken);
        var request = command.Request;
        var requestHash = command.IdempotencyKey is null ? null : HashRequest(request);

        if (await FindDuplicateAsync(command, requestHash, cancellationToken) is { } duplicate)
        {
            return duplicate;
        }

        var type = await db.NotificationTypes.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Name == request.NotificationType, cancellationToken);
        var channels = GetRequestedChannels(request, type);
        var templates = await LoadTemplatesAsync(type!.Id, request.Language, cancellationToken);

        var now = clock.GetUtcNow().UtcDateTime;
        var notification = NotificationMessage.Create(
            NewId(), type, request.Language ?? TemplateResolver.DefaultLanguage, command.CorrelationId, command.CallerId,
            command.IdempotencyKey, requestHash, now);

        var placeholders = request.Placeholders ?? new Dictionary<string, string>();
        foreach (var channel in channels)
        {
            var template = TemplateResolver.Resolve(templates, channel, request.Language);
            var rendered = TemplateEngine.Render(template, placeholders);
            notification.AddContent(template, rendered.Title, rendered.Body);
            logger.LogDebug("Template {TemplateId} v{TemplateVersion} ({Language}) resolved for {Channel}",
                template.Id, template.Version, template.Language, channel);
        }

        var outboxCount = 0;
        foreach (var userId in request.RecipientIds.Distinct(StringComparer.Ordinal))
        {
            var recipient = notification.AddRecipient(userId, NewId);
            foreach (var delivery in recipient.Deliveries)
            {
                db.OutboxMessages.Add(OutboxMessageFactory.Create(NewId(), notification, delivery, Activity.Current?.Id, now));
                outboxCount++;
            }
        }

        db.NotificationMessages.Add(notification);

        try
        {
            await db.SaveChangesAsync(cancellationToken); // one transaction for every row above
        }
        catch (UniqueConstraintException)
        {
            // Either a concurrent request with the same key won the race, or the commit succeeded but its reply was
            // lost and the automatic retry collided with our own rows. Both mean the notification exists.
            if (await FindDuplicateAsync(command, requestHash, cancellationToken) is { } winner)
            {
                return winner;
            }

            if (!await db.NotificationMessages.AsNoTracking().AnyAsync(existing => existing.Id == notification.Id, cancellationToken))
            {
                throw;
            }
        }

        NotificationDiagnostics.NotificationCreated(type.Name);
        logger.LogInformation(
            "Notification {NotificationId} of type {NotificationType} created with score {BaseRankingScore}: {RecipientCount} recipients, {OutboxCount} outbox messages",
            notification.Id, type.Name, notification.BaseRankingScore, notification.Recipients.Count, outboxCount);

        return new CreateNotificationResponse(notification.Id, nameof(OverallNotificationStatus.Pending), Duplicate: false);
    }

    private Guid NewId() => SequentialGuid.Create(clock);

    private static IReadOnlyList<NotificationChannel> GetRequestedChannels(CreateNotificationRequest request, NotificationType? type)
    {
        if (type is not { IsActive: true })
        {
            throw new RequestValidationException("notificationType", $"'{request.NotificationType}' is not an active notification type.");
        }

        var channels = ChannelNames.ParseSet(request.Channels).ToList();
        var unsupported = channels.Where(channel => !type.SupportedChannels.Supports(channel)).ToList();
        return unsupported.Count == 0
            ? channels
            : throw new RequestValidationException("channels", $"{type.Name} does not support: {string.Join(", ", unsupported)}.");
    }

    private async Task<List<NotificationTemplate>> LoadTemplatesAsync(Guid typeId, string? language, CancellationToken cancellationToken)
    {
        var languages = TemplateResolver.GetFallbackChain(language);
        return await db.NotificationTemplates.AsNoTracking()
            .Where(template => template.NotificationTypeId == typeId && template.IsActive && languages.Contains(template.Language))
            .ToListAsync(cancellationToken);
    }

    private async Task<CreateNotificationResponse?> FindDuplicateAsync(
        CreateNotificationCommand command, string? requestHash, CancellationToken cancellationToken)
    {
        if (command.IdempotencyKey is null)
        {
            return null;
        }

        var existing = await db.NotificationMessages.AsNoTracking()
            .Where(notification => notification.CreatedBy == command.CallerId && notification.IdempotencyKey == command.IdempotencyKey)
            .Select(notification => new { notification.Id, notification.RequestHash })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
        {
            return null;
        }

        if (existing.RequestHash != requestHash)
        {
            throw new IdempotencyKeyReusedException();
        }

        logger.LogInformation("Idempotent request matched existing notification {NotificationId}", existing.Id);
        return new CreateNotificationResponse(existing.Id, nameof(OverallNotificationStatus.Pending), Duplicate: true);
    }

    /// <summary>Order-independent, so a client that serialises the same request differently still matches.</summary>
    private static string HashRequest(CreateNotificationRequest request)
    {
        var canonical = JsonSerializer.SerializeToUtf8Bytes(new
        {
            request.NotificationType,
            Recipients = request.RecipientIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal),
            Channels = (int)ChannelNames.ParseSet(request.Channels),
            Language = request.Language?.ToLowerInvariant(),
            Placeholders = (request.Placeholders ?? new Dictionary<string, string>())
                .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => new[] { pair.Key, pair.Value }),
        });
        return Convert.ToHexString(SHA256.HashData(canonical));
    }
}
