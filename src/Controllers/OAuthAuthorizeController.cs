using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthAuthorizeController(
    ProberDbContext context,
    AuthorizeService authorize,
    AuthorizationCodeService codes) : ControllerBase
{
    [HttpGet("/oauth/authorize")]
    public async Task<IActionResult> Consent(string response_type, string client_id, string redirect_uri,
        string? state, string? code_challenge, string? code_challenge_method, string? nonce, string? scope,
        CancellationToken cancellationToken)
    {
        try
        {
            AuthorizeRequest request = await authorize.ResolveAsync(Request, response_type, client_id, redirect_uri,
                state, code_challenge, code_challenge_method, nonce, scope ?? "", cancellationToken);
            return Content(OAuthPages.Consent(request), "text/html; charset=utf-8");
        }
        catch (OAuthException exception)
        {
            return await RedirectOrShowAsync(redirect_uri, state, exception);
        }
    }

    [HttpPost("/oauth/authorize")]
    public async Task<IActionResult> Decide(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        try
        {
            AuthorizeRequest request = await authorize.ResolveAsync(Request, form["response_type"].ToString(),
                form["client_id"].ToString(), form["redirect_uri"].ToString(), form["state"], form["code_challenge"],
                null, form["nonce"], form["scope"].ToString(), cancellationToken);

            if (form["decision"].ToString() != "approve")
            {
                return RedirectWithError(request.RedirectUri, request.State, OAuthError.AccessDenied,
                    "The user denied the request.");
            }

            HashSet<string> granted = [.. form["granted"].Where(x => x is not null).Select(x => x!)];
            List<Scope> scopes = request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(granted.Contains)
                .Select(x => ScopeWire.TryParse(x, out Scope parsed) ? parsed : (Scope)(-1))
                .Where(x => (int)x >= 0)
                .ToList();

            if (scopes.Count == 0)
            {
                return RedirectWithError(request.RedirectUri, request.State, OAuthError.InvalidScope,
                    "No scope was approved.");
            }

            PersistenceAuthorization authorization = await authorize.ApproveAsync(request, scopes,
                form["external_id"], form["binding_label"], cancellationToken);
            string code = await codes.IssueAsync(request.App, request.User, authorization, request.RedirectUri,
                request.CodeChallenge, request.Nonce, scopes, cancellationToken);

            return Redirect(QueryHelpers.AddQueryString(request.RedirectUri, new Dictionary<string, string?>
            {
                ["code"] = code,
                ["state"] = request.State,
            }));
        }
        catch (OAuthException exception)
        {
            return await RedirectOrShowAsync(form["redirect_uri"].ToString(), form["state"], exception);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            string detail = string.Join(";", exception.Entries.Select(x =>
                $"{x.Metadata.ClrType.Name}:{x.State}:" +
                string.Join(",", x.Properties.Select(p => $"{p.Metadata.Name}={p.OriginalValue}->{p.CurrentValue}"))));
            return StatusCode(500, new { detail, inner = exception.InnerException?.Message });
        }
    }

    private async Task<IActionResult> RedirectOrShowAsync(string redirectUri, string? state,
        OAuthException exception)
    {
        bool registered = await context.Apps
            .AnyAsync(x => x.RedirectUris.Any(uri => uri.Uri == redirectUri));
        return registered
            ? RedirectWithError(redirectUri, state, exception.Error, exception.Message)
            : new ContentResult
            {
                Content = OAuthPages.Message("授权失败", exception.Message),
                ContentType = "text/html; charset=utf-8",
                StatusCode = (int)exception.StatusCode,
            };
    }

    private IActionResult RedirectWithError(string redirectUri, string? state, string error, string description) =>
        Redirect(QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?>
        {
            ["error"] = error,
            ["error_description"] = description,
            ["state"] = state,
        }));
}
