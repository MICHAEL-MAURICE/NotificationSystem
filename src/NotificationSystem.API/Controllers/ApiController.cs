using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NotificationSystem.Infrastructure.Security;

namespace NotificationSystem.API.Controllers;

[ApiController]
[Authorize]
[Produces("application/json")]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public abstract class ApiController : ControllerBase
{
    /// <summary>The caller, always taken from the validated token and never from the request.</summary>
    protected string UserId => User.FindFirst(JwtOptions.SubjectClaim)?.Value
        ?? throw new InvalidOperationException("The token has no subject.");
}
