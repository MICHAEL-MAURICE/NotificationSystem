using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Application.Ranking;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Infrastructure.Faults;
using NotificationSystem.Infrastructure.Messaging;
using NotificationSystem.Infrastructure.Persistence;
using NotificationSystem.Infrastructure.Push;

namespace NotificationSystem.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "NotificationDb";

    public static IServiceCollection AddPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<NotificationDbContext>(builder => builder.UseSqlServer(
            configuration.GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException($"The connection string '{ConnectionStringName}' is missing."),
            sql => sql.EnableRetryOnFailure(maxRetryCount: 4, maxRetryDelay: TimeSpan.FromSeconds(3), errorNumbersToAdd: null)));
        services.AddScoped<INotificationDbContext>(provider => provider.GetRequiredService<NotificationDbContext>());
        services.AddScoped<IOutboxStore, OutboxStore>();
        services.AddScoped<IInboxStore, InboxStore>();
        services.AddScoped<DatabaseInitializer>();
        return services;
    }

    public static IServiceCollection AddRabbitMq(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RabbitMqOptions>().Bind(configuration.GetSection(RabbitMqOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<RabbitMqTopology>();
        services.AddSingleton<QueueDepthReader>();
        services.AddSingleton<RabbitMqPublisher>();
        services.AddSingleton<IMessagePublisher>(provider => provider.GetRequiredService<RabbitMqPublisher>());

        // Built once from both sections, so a band above the queue's maximum priority stops the process at startup.
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<NotificationRankingOptions>>().Value
            .ToPriorityMap(provider.GetRequiredService<IOptions<RabbitMqOptions>>().Value.MaximumPriority));
        return services;
    }

    /// <summary>Hosts the consumer of one channel's queue in this process.</summary>
    public static IServiceCollection AddDeliveryConsumer(this IServiceCollection services, NotificationChannel channel) =>
        services.AddSingleton<IHostedService>(provider => ActivatorUtilities.CreateInstance<RabbitMqDeliveryConsumer>(provider, channel));

    public static IServiceCollection AddPushProvider(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<FcmOptions>().Bind(configuration.GetSection(FcmOptions.SectionName)).ValidateDataAnnotations().ValidateOnStart();
        services.AddSingleton<FakeFcmControl>();
        services.AddSingleton<IPushNotificationProvider>(provider =>
        {
            var options = provider.GetRequiredService<IOptions<FcmOptions>>();
            IPushNotificationProvider inner = options.Value.Provider == FcmProviderKind.Firebase
                ? ActivatorUtilities.CreateInstance<FirebasePushProvider>(provider)
                : ActivatorUtilities.CreateInstance<FakePushProvider>(provider);
            provider.GetRequiredService<ILoggerFactory>().CreateLogger("NotificationSystem.Push")
                .LogInformation("Push provider: {Provider}", options.Value.Provider);
            return new RateLimitedPushProvider(inner, options);
        });
        return services;
    }

    public static IServiceCollection AddFaultInjection(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var section = configuration.GetSection(FaultInjectionOptions.SectionName);
        if (!environment.IsProduction() && section.GetValue<FaultPoint>(nameof(FaultInjectionOptions.CrashAt)) != FaultPoint.None)
        {
            services.Configure<FaultInjectionOptions>(section);
            services.Replace(ServiceDescriptor.Singleton<IFaultInjector, CrashFaultInjector>());
        }

        return services;
    }

    public static IServiceCollection AddRetention(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<RetentionOptions>().Bind(configuration.GetSection(RetentionOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<RetentionCleaner>();
        return services;
    }
}
