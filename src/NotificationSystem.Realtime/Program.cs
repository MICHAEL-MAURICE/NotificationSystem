using Microsoft.AspNetCore.SignalR;
using NotificationSystem.Application;
using NotificationSystem.Contracts.Realtime;
using NotificationSystem.Domain.Configuration;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Hosting;
using NotificationSystem.Infrastructure.Observability;
using NotificationSystem.Infrastructure.Security;
using NotificationSystem.Realtime;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
builder.AddNotificationObservability("notification-realtime");
builder.Services.AddApplication(builder.Configuration);
builder.Services.AddPersistence(builder.Configuration);
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddNotificationAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddFaultInjection(builder.Configuration, builder.Environment);

builder.Services.AddSingleton<IUserIdProvider, SubjectUserIdProvider>();
var signalR = builder.Services.AddSignalR(options => options.EnableDetailedErrors = builder.Environment.IsDevelopment());

// Needed only when more than one instance runs. See docs/13-SignalR-Architecture.md.
var backplane = builder.Configuration["SignalR:RedisBackplane"];
if (!string.IsNullOrWhiteSpace(backplane))
{
    signalR.AddStackExchangeRedis(backplane, redis => redis.Configuration.ChannelPrefix = RedisChannel.Literal("notifications"));
}

// The hub and the queue consumer share this process on purpose.
builder.Services.AddDeliveryProcessing<SignalRDeliveryHandler>(builder.Configuration);
builder.Services.AddDeliveryConsumer(NotificationChannel.SignalR);
builder.Services.AddHealthChecks().AddSqlServerReadiness().AddRabbitMqReadiness().AddConsumerReadiness();
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));

var app = builder.Build();
if (!app.Environment.IsProduction())
{
    app.UseDefaultFiles();
    app.UseStaticFiles(); // the demonstration client
    app.MapGet("/demo-config.json", (IConfiguration configuration) => new
    {
        apiBaseUrl = configuration["Demo:ApiBaseUrl"] ?? "http://localhost:5080",
    });
}

app.UseAuthentication();
app.UseAuthorization();
app.MapHub<NotificationHub>(RealtimeContract.HubPath);
app.MapHealthEndpoints();
app.Run();

namespace NotificationSystem.Realtime
{
    /// <summary>Identifies this assembly to the tests.</summary>
    public sealed class RealtimeAssembly;
}
