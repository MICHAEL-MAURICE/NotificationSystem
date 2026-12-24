using NotificationSystem.Application;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Hosting;
using NotificationSystem.Infrastructure.Observability;
using NotificationSystem.Workers.Outbox;

// A web host only because containers need health endpoints. It serves nothing else.
var builder = WebApplication.CreateBuilder(args);
builder.AddNotificationObservability("notification-outbox-worker");
builder.Services.AddApplication(builder.Configuration);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddFaultInjection(builder.Configuration, builder.Environment);
builder.Services.AddOutboxDispatching(builder.Configuration);
builder.Services.AddRetention(builder.Configuration);
builder.Services.AddHostedService<OutboxPublisherWorker>();
builder.Services.AddHostedService<BacklogMonitor>();
builder.Services.AddHostedService<RetentionWorker>();
builder.Services.AddHealthChecks().AddSqlServerReadiness().AddRabbitMqReadiness();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
app.MapHealthEndpoints();
app.Run();

namespace NotificationSystem.Workers.Outbox
{
    public sealed class OutboxWorkerAssembly;
}
