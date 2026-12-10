using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Scope probes for the records surface until the real data endpoints land.</summary>
[ApiController]
public sealed class RecordsController : ControllerBase
{
    [HttpGet("/api/records")]
    [RequireScope(Scope.RecordsRead)]
    public IActionResult Read()
    {
        AccessTokenInfo info = BearerAuthService.Require(HttpContext);
        return new JsonResult(new { user = info.User.Id, scope = "records.read" });
    }

    [HttpPost("/api/records")]
    [RequireScope(Scope.RecordsWrite)]
    public IActionResult Write()
    {
        AccessTokenInfo info = BearerAuthService.Require(HttpContext);
        return new JsonResult(new { user = info.User.Id, scope = "records.write" });
    }
}
