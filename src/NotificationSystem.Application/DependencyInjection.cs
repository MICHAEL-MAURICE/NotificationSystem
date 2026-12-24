using System.Reflection;
using FluentValidation;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NotificationSystem.Application.Abstractions;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Application.Outbox;
using NotificationSystem.Application.Ranking;

namespace NotificationSystem.Application;

public static class DependencyInjection
{
    /// <summary>Registers the use cases: every command handler, query handler and validator in this assembly.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IFaultInjector, NoFaultInjector>();
        services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly(), includeInternalTypes: true);
        services.AddOptions<NotificationRankingOptions>().Bind(configuration.GetSection(NotificationRankingOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();

        foreach (var type in Assembly.GetExecutingAssembly().GetTypes().Where(type => type is { IsClass: true, IsAbstract: false }))
        {
            foreach (var contract in type.GetInterfaces().Where(contract => contract.IsGenericType
                && (contract.GetGenericTypeDefinition() == typeof(ICommandHandler<,>)
                    || contract.GetGenericTypeDefinition() == typeof(IQueryHandler<,>))))
            {
                services.AddScoped(contract, type);
            }
        }

        return services;
    }

    /// <summary>For the host that publishes the outbox.</summary>
    public static IServiceCollection AddOutboxDispatching(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<OutboxDispatcher>();
        return services;
    }

    /// <summary>For a host that consumes one channel's queue.</summary>
    public static IServiceCollection AddDeliveryProcessing<THandler>(this IServiceCollection services, IConfiguration configuration)
        where THandler : class, IChannelDeliveryHandler
    {
        services.AddOptions<DeliveryOptions>().Bind(configuration.GetSection(DeliveryOptions.SectionName))
            .ValidateDataAnnotations().ValidateOnStart();
        services.AddScoped<IChannelDeliveryHandler, THandler>();
        services.AddScoped<DeliveryProcessor>();
        return services;
    }
}
