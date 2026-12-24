using NotificationSystem.Application;
using NotificationSystem.Application.Delivery;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Hosting;
using NotificationSystem.Infrastructure.Observability;
using NotificationSystem.Infrastructure.Push;

var builder = WebApplication.CreateBuilder(args);
builder.AddNotificationObservability("notification-fcm-worker");
builder.Services.AddApplication(builder.Configuration);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddFaultInjection(builder.Configuration, builder.Environment);
builder.Services.AddPushProvider(builder.Configuration);
builder.Services.AddDeliveryProcessing<FcmDeliveryHandler>(builder.Configuration);
builder.Services.AddDeliveryConsumer(NotificationChannel.FCM);
builder.Services.AddHealthChecks().AddSqlServerReadiness().AddRabbitMqReadiness().AddConsumerReadiness();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
app.MapHealthEndpoints();

// Lets the failure simulations switch the fake provider to an outage and back. Never available in Production.
if (!app.Environment.IsProduction()
    && app.Configuration.GetValue($"{FcmOptions.SectionName}:{nameof(FcmOptions.Provider)}", FcmProviderKind.Fake) == FcmProviderKind.Fake)
{
    app.MapGet("/dev/fake-fcm", (FakeFcmControl control) => new { mode = control.Mode.ToString(), calls = control.Calls });
    app.MapPut("/dev/fake-fcm/{mode}", (FakeFcmMode mode, FakeFcmControl control) =>
    {
        control.Mode = mode;
        return Results.NoContent();
    });
}

app.Run();

namespace NotificationSystem.Workers.FCM
{
    public sealed class FcmWorkerAssembly;
}
