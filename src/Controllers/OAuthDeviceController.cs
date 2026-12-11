using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthDeviceController(
    ProberDbContext context,
    ICurrentUser currentUser,
    GrantStore grants,
    TimeProvider time) : ControllerBase
{
    [HttpGet("/oauth/device")]
    public async Task<IActionResult> Page(string? user_code, CancellationToken cancellationToken)
    {
        DeviceCode? row = await LookupAsync(user_code, cancellationToken);
        return Content(OAuthPages.Device(row?.UserCode ?? user_code ?? "",
            row?.Scope, row?.App?.Name), "text/html; charset=utf-8");
    }

    [HttpPost("/oauth/device")]
    public async Task<IActionResult> Decide(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        DeviceCode? row = await LookupAsync(form["user_code"].ToString(), cancellationToken);
        if (row is null)
        {
            return Html(OAuthPages.Device("", null, null, "验证码无效。"), 400);
        }

        User? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Html(OAuthPages.Device(row.UserCode, row.Scope, row.App?.Name, "请先登录。"), 401);
        }

        if (row.State != DeviceCodeState.Pending || row.ExpiresAt <= time.GetUtcNow())
        {
            return Html(OAuthPages.Device(row.UserCode, row.Scope, row.App?.Name, "验证码已过期或已处理。"), 400);
        }

        row.UserId = user.Id;
        row.DecidedAt = time.GetUtcNow();

        if (form["decision"].ToString() != "approve")
        {
            row.State = DeviceCodeState.Denied;
            await context.SaveChangesAsync(cancellationToken);
            return Content(OAuthPages.Message("已拒绝", "可以回到设备了。"), "text/html; charset=utf-8");
        }

        HashSet<string> checkedScopes = [.. form["granted"].Where(x => x is not null).Select(x => x!)];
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
            return Html(OAuthPages.Message("授权失败", exception.Message), (int)exception.StatusCode);
        }

        row.AuthorizationId = authorization.Id;
        row.State = DeviceCodeState.Approved;
        await context.SaveChangesAsync(cancellationToken);

        return Content(OAuthPages.Message("已同意", "可以回到设备了。"), "text/html; charset=utf-8");
    }

    private IActionResult Html(string content, int statusCode = 200) =>
        new ContentResult { Content = content, ContentType = "text/html; charset=utf-8", StatusCode = statusCode };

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
}
