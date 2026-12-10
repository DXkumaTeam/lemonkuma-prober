using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Settings surface for the user's own token; the secret is returned only on issue.</summary>
[ApiController]
public sealed class PersonalTokenController(
    ProberDbContext context,
    PersonalTokenService tokens,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpGet("/api/personal-token")]
    public async Task<IActionResult> Status(CancellationToken cancellationToken)
    {
        User? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Sign in first." });
        }

        var active = await context.PersonalTokens
            .Where(x => x.UserId == user.Id && x.RevokedAt == null)
            .Select(x => new { x.ExpiresAt })
            .SingleOrDefaultAsync(cancellationToken);

        return new JsonResult(new { exists = active is not null, expires_at = active?.ExpiresAt });
    }

    [HttpPost("/api/personal-token")]
    public async Task<IActionResult> Issue(CancellationToken cancellationToken)
    {
        User? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Sign in first." });
        }

        PersonalTokenIssue issue = await tokens.IssueAsync(user, cancellationToken);
        return StatusCode(StatusCodes.Status201Created,
            new { token = issue.Token, expires_at = issue.ExpiresAt });
    }

    [HttpDelete("/api/personal-token")]
    public async Task<IActionResult> Revoke(CancellationToken cancellationToken)
    {
        User? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Sign in first." });
        }

        return await tokens.RevokeAsync(user.Id, cancellationToken) ? NoContent() : NotFound();
    }
}
