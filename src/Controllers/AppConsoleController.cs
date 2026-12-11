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
/// Minimal self-service application console. Login is whatever <see cref="ICurrentUser"/> says;
/// write scopes park an application in review, and configured admin names can approve it.
/// </summary>
public sealed class AppConsoleController(
    ProberDbContext context,
    ICurrentUser currentUser,
    IOptions<OAuthOptions> options,
    TimeProvider time) : ControllerBase, IActionFilter
{
    private static readonly HashSet<string> s_allScopes = [.. ScopeWire.All];

    private string Pfx => Request.PathBase.Value ?? "";

    /// <summary>A personal-token-only instance has nothing for the console to manage.</summary>
    public void OnActionExecuting(ActionExecutingContext context)
    {
        if (options.Value.ThirdPartyAppsEnabled)
        {
            return;
        }

        context.Result = new ContentResult
        {
            Content = ConsolePages.Message(Pfx, "第三方应用已关闭", "本实例只提供 Personal Token。"),
            ContentType = "text/html; charset=utf-8",
            StatusCode = 403,
        };
    }

    public void OnActionExecuted(ActionExecutedContext context)
    {
    }

    [HttpGet("/console")]
    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "请先登录。"), 401);
        }

        List<App> owned = await context.Apps.Include(x => x.Scopes)
            .Where(x => x.Authorizations.Any(a => a.UserId == user.Id))
            .OrderBy(x => x.Name).ToListAsync(cancellationToken);
        bool admin = IsAdmin(user);
        List<App> pending = admin
            ? await context.Apps.Include(x => x.Scopes)
                .Where(x => x.ReviewState == ReviewState.Pending)
                .OrderBy(x => x.CreatedAt).ToListAsync(cancellationToken)
            : [];
        return Html(ConsolePages.Index(Pfx, owned, pending, admin, Request.Query["notice"].ToString() is { Length: > 0 } notice
            ? notice
            : null));
    }

    [HttpGet("/console/apps/new")]
    public async Task<IActionResult> New(CancellationToken cancellationToken)
    {
        if (await currentUser.GetAsync(Request, cancellationToken) is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "请先登录。"), 401);
        }

        return Html(ConsolePages.Form(Pfx, null, [], null, null, null));
    }

    [HttpPost("/console/apps")]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "请先登录。"), 401);
        }

        Validate result = await ReadAsync(null, cancellationToken);
        if (result.Error is not null)
        {
            return Html(ConsolePages.Form(Pfx, null, result.RedirectUris, null, result.Error, null), 400);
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
        return Html(ConsolePages.Form(Pfx, app, result.RedirectUris, secret, null,
            app.ReviewState == ReviewState.Pending ? "含写权限，已提交审核。" : null));
    }

    [HttpGet("/console/apps/{id:guid}")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return user is null
                ? Html(ConsolePages.Message(Pfx, "应用控制台", "请先登录。"), 401)
                : Html(ConsolePages.Message(Pfx, "应用控制台", "应用不存在。"), 404);
        }

        return Html(ConsolePages.Form(Pfx, app, app.RedirectUris.Select(x => x.Uri).ToList(), null, null,
            Request.Query["notice"].ToString() is { Length: > 0 } notice ? notice : null));
    }

    [HttpPost("/console/apps/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return user is null
                ? Html(ConsolePages.Message(Pfx, "应用控制台", "请先登录。"), 401)
                : Html(ConsolePages.Message(Pfx, "应用控制台", "应用不存在。"), 404);
        }

        Validate result = await ReadAsync(app, cancellationToken);
        if (result.Error is not null)
        {
            return Html(ConsolePages.Form(Pfx, app, result.RedirectUris, null, result.Error, null), 400);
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
            app.RedirectUris.Add(new AppRedirectUri { Uri = uri });
        }

        app.Scopes.Clear();
        foreach (Scope scope in result.Scopes)
        {
            app.Scopes.Add(new AppScope { Scope = scope });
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
        return Redirect("/console/apps/" + app.Id + "?notice=" + Uri.EscapeDataString(notice));
    }

    [HttpPost("/console/apps/{id:guid}/secret")]
    public async Task<IActionResult> RotateSecret(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "应用不存在。"), 404);
        }

        if (app.DeploymentKind != DeploymentKind.Confidential)
        {
            return Html(ConsolePages.Form(Pfx, app, app.RedirectUris.Select(x => x.Uri).ToList(), null,
                "公开客户端没有 secret。", null), 400);
        }

        string secret = NewSecret();
        app.ClientSecretHash = TokenHasher.Hash(secret);
        await context.SaveChangesAsync(cancellationToken);
        return Html(ConsolePages.Form(Pfx, app, app.RedirectUris.Select(x => x.Uri).ToList(), secret, null,
            "旧 secret 立即失效。"));
    }

    [HttpPost("/console/apps/{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        App? app = user is null ? null : await OwnedAsync(id, user.Id, cancellationToken);
        if (app is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "应用不存在。"), 404);
        }

        context.Apps.Remove(app);
        await context.SaveChangesAsync(cancellationToken);
        string notice = $"已删除 {app.Name}，其授权一并撤销。";
        return Redirect("/console?notice=" + Uri.EscapeDataString(notice));
    }

    [HttpPost("/console/apps/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null || !IsAdmin(user))
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "需要管理员身份。"), 403);
        }

        App? app = await context.Apps.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (app is null)
        {
            return Html(ConsolePages.Message(Pfx, "应用控制台", "应用不存在。"), 404);
        }

        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        app.ReviewState = form["decision"].ToString() == "reject" ? ReviewState.Rejected : ReviewState.Approved;
        await context.SaveChangesAsync(cancellationToken);
        string notice = $"{app.Name} 已{(app.ReviewState == ReviewState.Approved ? "通过" : "拒绝")}。";
        return Redirect("/console?notice=" + Uri.EscapeDataString(notice));
    }

    private sealed record Validate(string? Error, string? Name, string? Description, string? Homepage,
        DeploymentKind DeploymentKind, List<string> RedirectUris, List<Scope> Scopes)
    {
        public bool HasWrite => Scopes.Any(x => x is Scope.RecordsWrite or Scope.SyncTrigger);
    }

    private async Task<Validate> ReadAsync(App? app, CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        string name = form["name"].ToString().Trim();
        string? description = NullIfEmpty(form["description"].ToString().Trim());
        string? homepage = NullIfEmpty(form["homepage"].ToString().Trim());
        DeploymentKind kind = Enum.TryParse(form["deployment_kind"].ToString(), out DeploymentKind parsed)
            ? parsed
            : DeploymentKind.Confidential;

        List<string> uris = [];
        foreach (string line in form["redirect_uris"].ToString()
                     .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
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

        HashSet<string> requested = [.. form["scope"].Where(x => x is not null).Select(x => x!)];
        List<Scope> scopes = [];
        foreach (string wire in requested)
        {
            if (!s_allScopes.Contains(wire) || !ScopeWire.TryParse(wire, out Scope scope))
            {
                return new($"未知 scope：{wire}", name, description, homepage, kind, uris, []);
            }

            scopes.Add(scope);
        }

        string? error =
            name.Length is 0 or > 20 ? "名称需要 1–20 字。"
            : description?.Length > 100 ? "描述最多 100 字。"
            : homepage?.Length > 400 ? "主页最多 400 字。"
            : uris.Count > 10 ? "回调地址最多 10 个。"
            : null;

        await Task.CompletedTask;
        return new(error, name, description, homepage, kind, uris, scopes);
    }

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

    private IActionResult Html(string content, int statusCode = 200) =>
        new ContentResult { Content = content, ContentType = "text/html; charset=utf-8", StatusCode = statusCode };
}
