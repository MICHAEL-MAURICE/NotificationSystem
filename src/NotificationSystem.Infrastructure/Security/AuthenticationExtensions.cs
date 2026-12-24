using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using NotificationSystem.Contracts.Realtime;

namespace NotificationSystem.Infrastructure.Security;

public static class Roles
{
    public const string Admin = "admin";
    public const string Producer = "producer";
}

public static class Policies
{
    public const string Admin = "Admin";
    public const string CreateNotifications = "CreateNotifications";
}

public sealed class JwtOptions
{
    public const string SectionName = "Authentication";
    public const string SubjectClaim = "sub";
    public const string RoleClaim = "role";
    public const int MinimumKeyLength = 32;

    /// <summary>An OpenID Connect issuer. When set, tokens are checked with its published keys and SigningKey is ignored.</summary>
    public string? Authority { get; set; }
    [Required] public string Issuer { get; set; } = "notification-system";
    [Required] public string Audience { get; set; } = "notification-system";

    /// <summary>A shared secret of at least 32 characters, for local development.</summary>
    public string? SigningKey { get; set; }

    /// <summary>Allows anyone to obtain any token. Refused in Production.</summary>
    public bool EnableDevelopmentTokens { get; set; }

    public SymmetricSecurityKey CreateSigningKey() => new(Encoding.UTF8.GetBytes(SigningKey!));
}

public static class AuthenticationExtensions
{
    public static IServiceCollection AddNotificationAuthentication(
        this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment)
    {
        var options = configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
        if (options.EnableDevelopmentTokens && environment.IsProduction())
        {
            throw new InvalidOperationException("Authentication:EnableDevelopmentTokens must not be used in Production.");
        }

        if (string.IsNullOrWhiteSpace(options.Authority) && (options.SigningKey?.Length ?? 0) < JwtOptions.MinimumKeyLength)
        {
            throw new InvalidOperationException(
                $"Set Authentication:Authority, or an Authentication:SigningKey of at least {JwtOptions.MinimumKeyLength} characters.");
        }

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(bearer =>
        {
            bearer.MapInboundClaims = false;
            bearer.Audience = options.Audience;
            bearer.TokenValidationParameters = new TokenValidationParameters
            {
                ValidIssuer = options.Issuer,
                ValidAudience = options.Audience,
                NameClaimType = JwtOptions.SubjectClaim,
                RoleClaimType = JwtOptions.RoleClaim,
                ClockSkew = TimeSpan.FromSeconds(30),
            };

            if (string.IsNullOrWhiteSpace(options.Authority))
            {
                bearer.TokenValidationParameters.IssuerSigningKey = options.CreateSigningKey();
            }
            else
            {
                bearer.Authority = options.Authority;
            }

            // Browsers cannot set headers on a WebSocket, so SignalR sends the token in the query string. It is accepted
            // there for the hub only. Request logging records paths without query strings.
            bearer.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var token = context.Request.Query["access_token"].ToString();
                    if (token.Length > 0 && context.HttpContext.Request.Path.StartsWithSegments(RealtimeContract.HubPath))
                    {
                        context.Token = token;
                    }

                    return Task.CompletedTask;
                },
            };
        });

        services.AddAuthorizationBuilder()
            .AddPolicy(Policies.Admin, policy => policy.RequireRole(Roles.Admin))
            .AddPolicy(Policies.CreateNotifications, policy => policy.RequireRole(Roles.Producer, Roles.Admin));
        return services;
    }
}
