using System.Text.Json.Serialization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.OpenApi;
using NotificationSystem.API;
using NotificationSystem.Application;
using NotificationSystem.Infrastructure;
using NotificationSystem.Infrastructure.Hosting;
using NotificationSystem.Infrastructure.Observability;
using NotificationSystem.Infrastructure.Persistence;
using NotificationSystem.Infrastructure.Security;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.AddNotificationObservability("notification-api");
builder.Services.AddApplication(builder.Configuration);
builder.Services.AddPersistence(builder.Configuration);

// "--migrate" turns this program into a one-shot job: update the database, then exit.
if (args.Contains("--migrate"))
{
    await using var job = builder.Build();
    await using var scope = job.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<DatabaseInitializer>().InitializeAsync(CancellationToken.None);
    return;
}

builder.Services.AddNotificationAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddControllers().AddJsonOptions(json =>
    json.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks().AddSqlServerReadiness();
builder.Services.AddCors(cors => cors.AddDefaultPolicy(policy => policy
    .WithOrigins(builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [])
    .AllowAnyHeader().AllowAnyMethod()));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

builder.Services.AddSwaggerGen(swagger =>
{
    swagger.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Notification System API",
        Version = "v1",
        Description = "Creates notifications and serves each user's inbox. Delivery happens asynchronously over SignalR and FCM.",
    });
    swagger.IncludeXmlComments(Path.Combine(AppContext.BaseDirectory, "NotificationSystem.API.xml"));
    swagger.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "In development, get a token from POST /api/dev/token.",
    });
    swagger.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("Bearer", document)] = [],
    });
});

var app = builder.Build();
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options => options.GetLevel = (context, _, exception) =>
    exception is not null || context.Response.StatusCode >= 500 ? Serilog.Events.LogEventLevel.Error
    : context.Request.Path.StartsWithSegments("/health") ? Serilog.Events.LogEventLevel.Debug
    : Serilog.Events.LogEventLevel.Information);
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

if (!app.Environment.IsProduction())
{
    app.UseSwagger();
    app.UseSwaggerUI(ui => ui.SwaggerEndpoint("/swagger/v1/swagger.json", "Notification System API v1"));
}

app.MapControllers();
app.MapHealthEndpoints();
app.MapDevelopmentTokens();
app.Run();

namespace NotificationSystem.API
{
    /// <summary>Identifies this assembly to the tests.</summary>
    public sealed class ApiAssembly;
}
