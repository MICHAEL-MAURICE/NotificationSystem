using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.API;

public sealed record DevelopmentTokenRequest(string UserId, IReadOnlyList<string>? Roles);

public sealed record DevelopmentTokenResponse(string AccessToken, int ExpiresInSeconds);

/// <summary>Stands in for an identity provider on a developer's machine. Not mapped unless it is explicitly enabled.</summary>
public static class DevelopmentTokens
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(8);

    public static void MapDevelopmentTokens(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<JwtOptions>>().Value;
        if (!options.EnableDevelopmentTokens || !string.IsNullOrWhiteSpace(options.Authority))
        {
            return;
        }

        app.MapPost("/api/dev/token", (DevelopmentTokenRequest request) => string.IsNullOrWhiteSpace(request.UserId) || request.UserId.Length > 100
                ? Results.ValidationProblem(new Dictionary<string, string[]> { ["userId"] = ["Enter 1 to 100 characters."] })
                : Results.Ok(new DevelopmentTokenResponse(Create(options, request.UserId, request.Roles ?? []), (int)Lifetime.TotalSeconds)))
            .WithTags("Development").WithSummary("Development only: issues a token for any user and any role.").AllowAnonymous();
    }

    public static string Create(JwtOptions options, string userId, IEnumerable<string> roles) => new JsonWebTokenHandler().CreateToken(
        new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = options.Audience,
            Expires = DateTime.UtcNow.Add(Lifetime),
            Subject = new ClaimsIdentity(
                [new Claim(JwtOptions.SubjectClaim, userId), .. roles.Select(role => new Claim(JwtOptions.RoleClaim, role))]),
            SigningCredentials = new SigningCredentials(options.CreateSigningKey(), SecurityAlgorithms.HmacSha256),
        });
}
