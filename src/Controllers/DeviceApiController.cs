using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Controllers;

/// <summary>JSON behind the frontend's device-code confirmation page.</summary>
[ApiController]
public sealed class DeviceApiController(
    ProberDbContext context,
    ICurrentUser currentUser,
    GrantStore grants,
    TimeProvider time) : ControllerBase
{
    [HttpGet("/api/device")]
    public async Task<IActionResult> Describe(string? user_code, CancellationToken cancellationToken)
    {
        DeviceCode? row = await LookupAsync(user_code, cancellationToken);
        return row is null
            ? Error(400, "验证码无效。")
            : Ok(new
            {
                userCode = row.UserCode,
                scope = row.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries),
                appName = row.App?.Name,
            });
    }

    [HttpPost("/api/device")]
    public async Task<IActionResult> Decide([FromBody] DecisionInput input, CancellationToken cancellationToken)
    {
        DeviceCode? row = await LookupAsync(input.UserCode, cancellationToken);
        if (row is null)
        {
            return Error(400, "验证码无效。");
        }

        User? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Error(401, "请先登录。");
        }

        if (row.State != DeviceCodeState.Pending || row.ExpiresAt <= time.GetUtcNow())
        {
            return Error(400, "验证码已过期或已处理。");
        }

        row.UserId = user.Id;
        row.DecidedAt = time.GetUtcNow();

        if (input.Decision != "approve")
        {
            row.State = DeviceCodeState.Denied;
            await context.SaveChangesAsync(cancellationToken);
            return Ok(new { message = "已拒绝", state = row.State.ToString() });
        }

        HashSet<string> checkedScopes = [.. input.Granted ?? []];
        List<Scope> scopes = row.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(x => checkedScopes.Count == 0 || checkedScopes.Contains(x))
            .Select(x => ScopeWire.TryParse(x, out Scope parsed) ? parsed : (Scope)(-1))
            .ToList();

        PersistenceAuthorization authorization;
        try
        {
            authorization = await grants.UpsertAsync(user, row.App!, scopes,
                row.SubjectRef, row.BindingLabel, cancellationToken);
        }
        catch (OAuthException exception)
        {
            // The refusal is final for this code: polling answers access_denied, a retry needs a
            // fresh device authorization (and a reviewed app or a freed slot).
            row.State = DeviceCodeState.Denied;
            await context.SaveChangesAsync(cancellationToken);
            return StatusCode((int)exception.StatusCode, new { error = exception.Message });
        }

        row.AuthorizationId = authorization.Id;
        row.State = DeviceCodeState.Approved;
        await context.SaveChangesAsync(cancellationToken);
        return Ok(new { message = "已同意", state = row.State.ToString() });
    }

    public sealed record DecisionInput(string? UserCode, string? Decision, List<string>? Granted);

    private async Task<DeviceCode?> LookupAsync(string? userCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(userCode))
        {
            return null;
        }

        string normalized = userCode.Trim().ToUpperInvariant();
        return await context.DeviceCodes
            .Include(x => x.App)
            .SingleOrDefaultAsync(x => x.UserCode == normalized, cancellationToken);
    }

    private ObjectResult Error(int statusCode, string message) =>
        StatusCode(statusCode, new { error = message });
}
