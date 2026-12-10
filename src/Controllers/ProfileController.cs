using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Minimal authenticated surface that exercises the shared Bearer middleware.</summary>
[ApiController]
public sealed class ProfileController : ControllerBase
{
    [HttpGet("/api/me")]
    [RequireScope(Scope.ProfileRead)]
    public IActionResult Me()
    {
        AccessTokenInfo info = BearerAuthService.Require(HttpContext);
        return new JsonResult(new
        {
            sub = info.User.Id,
            username = info.User.DisplayName,
            client_id = info.App?.ClientId ?? "personal",
            scope = ScopeWire.Canonicalize(info.Scopes),
        });
    }
}
