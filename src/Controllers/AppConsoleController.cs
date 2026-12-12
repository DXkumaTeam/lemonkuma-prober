using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Security.Cryptography;
using PersistenceUser = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Controllers;

/// <summary>
/// Self-service application console API. Login is whatever <see cref="ICurrentUser"/> says; write
/// scopes park an application in review, and configured admin names can approve it.
/// </summary>
public sealed class AppConsoleController(
    ProberDbContext context,
    ICurrentUser currentUser,
    IOptions<OAuthOptions> options,
    TimeProvider time) : ControllerBase, IActionFilter
{
    private static readonly HashSet<string> s_allScopes = [.. ScopeWire.All];

    /// <summary>A personal-token-only instance has nothing for the console to manage.</summary>
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (options.Value.ThirdPartyAppsEnabled)
        {
            return;
        }

        context.Result = Error(403, "第三方应用已关闭：本实例只提供 Personal Token。");
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }

    [HttpGet("/api/apps")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Error(401, "请先登录。");
        }

        List<App> owned = await context.Apps.Include(x => x.Scopes).Include(x => x.RedirectUris)
            .Where(x => x.Authorizations.Any(a => a.UserId == user.Id))
            .OrderBy(x => x.Name).ToListAsync(cancellationToken);
        bool admin = IsAdmin(user);
        List<App> pending = admin
            ? await context.Apps.Include(x => x.Scopes).Include(x => x.RedirectUris)
                .Where(x => x.ReviewState == ReviewState.Pending)
                .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken)
            : [];
        string? notice = Request.Query["notice"].ToString() is { Length: > 0 } value ? value : null;
        return Ok(new
        {
            owned = owned.Select(x => View(x)),
            pending = pending.Select(x => View(x)),
            admin,
            notice,
        });
    }

    [HttpGet("/api/apps/new")]
    public async Task<IActionResult> New(CancellationToken cancellationToken)
    {
        if (await currentUser.GetAsync(Request, cancellationToken) is null)
        {
            return Error(401, "请先登录。");
        }

        return Ok(new
        {
            scopes = ScopeWire.All,
            deploymentKinds = Enum.GetNames<DeploymentKind>(),
        });
    }

    [HttpPost("/api/apps")]
    public async Task<IActionResult> Create([FromBody] AppInput input, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Error(401, "请先登录。");
        }

        Validation result = Validate(input);
        if (result.Error is not null)
        {
            return Error(400, result.Error);
        }

        string clientId = "lk_" + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(12));
        App app = new()
        {
            ClientId = clientId,
            ClientSecretHash = "",
            Name = result.Name!,
            Description = result.Description,
            Homepage = result.Homepage,
            DeploymentKind = result.DeploymentKind,
            ReviewState = result.HasWrite ? ReviewState.Pending : ReviewState.Approved,
            CreatedAt = time.GetUtcNow(),
        };
        foreach (string uri in result.RedirectUris)
        {
            app.RedirectUris.Add(new AppRedirectUri { Uri = uri });
        }

        foreach (Scope scope in result.Scopes)
        {
            app.Scopes.Add(new AppScope { Scope = scope });
        }

        string? secret = null;
        if (app.DeploymentKind == DeploymentKind.Confidential)
        {
            secret = NewSecret();
            app.ClientSecretHash = TokenHasher.Hash(secret);
        }

        app.Authorizations.Add(new Persistence.Authorization { UserId = user.Id });
        context.Apps.Add(app);
        await context.SaveChangesAsync(cancellationToken);
        return StatusCode(201, View(app, secret,
            app.ReviewState == ReviewState.Pending ? "含写权限，已提交审核。" : null));
    }

    [HttpGet("/api/apps/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return user is null ? Error(401, "请先登录。") : Error(404, "应用不存在。");
        }

        string? notice = Request.Query["notice"].ToString() is { Length: > 0 } value ? value : null;
        return Ok(View(app, notice: notice));
    }

    [HttpPost("/api/apps/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] AppInput input,
        CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return user is null ? Error(401, "请先登录。") : Error(404, "应用不存在。");
        }

        Validation result = Validate(input);
        if (result.Error is not null)
        {
            return Error(400, result.Error);
        }

        bool writeAdded = result.HasWrite &&
            app.Scopes.All(x => x.Scope is not (Scope.RecordsWrite or Scope.SyncTrigger));
        app.Name = result.Name!;
        app.Description = result.Description;
        app.Homepage = result.Homepage;
        app.DeploymentKind = result.DeploymentKind;
        app.RedirectUris.Clear();
        foreach (string uri in result.RedirectUris)
        {
            AppRedirectUri row = new() { Uri = uri };
            context.Set<AppRedirectUri>().Add(row);
            app.RedirectUris.Add(row);
        }

        app.Scopes.Clear();
        foreach (Scope scope in result.Scopes)
        {
            AppScope row = new() { Scope = scope };
            context.Set<AppScope>().Add(row);
            app.Scopes.Add(row);
        }

        if (result.HasWrite)
        {
            app.ReviewState = writeAdded ? ReviewState.Pending : app.ReviewState;
        }
        else
        {
            app.ReviewState = ReviewState.Approved;
        }

        if (app.DeploymentKind == DeploymentKind.Public)
        {
            app.ClientSecretHash = "";
        }

        await context.SaveChangesAsync(cancellationToken);
        string notice = result.HasWrite && app.ReviewState == ReviewState.Pending
            ? "写权限有变化，重新进入审核。"
            : "已保存。";
        return Ok(View(app, notice: notice));
    }

    [HttpPost("/api/apps/{id:guid}/secret")]
    public async Task<IActionResult> RotateSecret(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return Error(404, "应用不存在。");
        }

        if (app.DeploymentKind != DeploymentKind.Confidential)
        {
            return Error(400, "公开客户端没有 secret。");
        }

        string secret = NewSecret();
        app.ClientSecretHash = TokenHasher.Hash(secret);
        await context.SaveChangesAsync(cancellationToken);
        return Ok(View(app, secret, "旧 secret 立即失效。"));
    }

    [HttpPost("/api/apps/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return Error(404, "应用不存在。");
        }

        context.Apps.Remove(app);
        await context.SaveChangesAsync(cancellationToken);
        return Ok(new { notice = $"已删除 {app.Name}，其授权一并撤销。" });
    }

    [HttpPost("/api/apps/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, [FromBody] ReviewInput input,
        CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null || !IsAdmin(user))
        {
            return Error(403, "需要管理员身份。");
        }

        App? app = await context.Apps.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (app is null)
        {
            return Error(404, "应用不存在。");
        }

        app.ReviewState = input.Decision == "reject" ? ReviewState.Rejected : ReviewState.Approved;
        await context.SaveChangesAsync(cancellationToken);
        return Ok(new
        {
            notice = $"{app.Name} 已{(app.ReviewState == ReviewState.Approved ? "通过" : "拒绝")}。",
        });
    }

    public sealed record AppInput(string? Name, string? Description, string? Homepage,
        string? DeploymentKind, List<string>? RedirectUris, List<string>? Scopes);

    public sealed record ReviewInput(string? Decision);

    private sealed record Validation(string? Error, string? Name, string? Description, string? Homepage,
        DeploymentKind DeploymentKind, List<string> RedirectUris, List<Scope> Scopes)
    {
        public bool HasWrite => Scopes.Any(x => x is Scope.RecordsWrite or Scope.SyncTrigger);
    }

    private static Validation Validate(AppInput input)
    {
        string name = (input.Name ?? "").Trim();
        string? description = NullIfEmpty((input.Description ?? "").Trim());
        string? homepage = NullIfEmpty((input.Homepage ?? "").Trim());
        DeploymentKind kind = Enum.TryParse(input.DeploymentKind, out DeploymentKind parsed)
            ? parsed
            : DeploymentKind.Confidential;

        List<string> uris = [];
        foreach (string raw in input.RedirectUris ?? [])
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (!Uri.TryCreate(line, UriKind.Absolute, out Uri? uri) ||
                uri.Scheme is not ("http" or "https"))
            {
                return new($"回调地址不是绝对 http(s) URL：{line}", name, description, homepage, kind,
                    [.. uris, line], []);
            }

            if (!uris.Contains(line))
            {
                uris.Add(line);
            }
        }

        List<Scope> scopes = [];
        foreach (string wire in input.Scopes ?? [])
        {
            if (!s_allScopes.Contains(wire) || !ScopeWire.TryParse(wire, out Scope scope))
            {
                return new($"未知 scope：{wire}", name, description, homepage, kind, uris, []);
            }

            if (!scopes.Contains(scope))
            {
                scopes.Add(scope);
            }
        }

        string? error =
            name.Length is 0 or > 20 ? "名称需要 1–20 字。"
            : description?.Length > 100 ? "描述最多 100 字。"
            : homepage?.Length > 400 ? "主页最多 400 字。"
            : uris.Count > 10 ? "回调地址最多 10 个。"
            : null;

        return new(error, name, description, homepage, kind, uris, scopes);
    }

    private object View(App app, string? secret = null, string? notice = null) => new
    {
        id = app.Id,
        clientId = app.ClientId,
        name = app.Name,
        description = app.Description,
        homepage = app.Homepage,
        deploymentKind = app.DeploymentKind.ToString(),
        reviewState = app.ReviewState.ToString(),
        scopes = app.Scopes.Select(x => ScopeWire.ToWire(x.Scope)),
        redirectUris = app.RedirectUris.Select(x => x.Uri),
        secret,
        notice,
    };

    private bool IsAdmin(PersistenceUser user) =>
        user.DisplayName is { } name &&
        options.Value.AdminUsers.Contains(name, StringComparer.OrdinalIgnoreCase);

    private Task<App?> OwnedAsync(Guid id, Guid userId, CancellationToken cancellationToken) =>
        context.Apps
            .Include(x => x.Scopes)
            .Include(x => x.RedirectUris)
            .Include(x => x.Authorizations)
            .SingleOrDefaultAsync(x => x.Id == id && x.Authorizations.Any(a => a.UserId == userId),
                cancellationToken);

    private static string NewSecret() => "lks_" + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private ObjectResult Error(int statusCode, string message) =>
        StatusCode(statusCode, new { error = message });
}
