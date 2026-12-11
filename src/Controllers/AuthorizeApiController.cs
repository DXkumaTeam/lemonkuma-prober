using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Lemonkuma.Prober.Controllers;

/// <summary>JSON behind the frontend's consent page: describe a request, then apply the decision.</summary>
[ApiController]
public sealed class AuthorizeApiController(
    ProberDbContext context,
    AuthorizeService authorize,
    AuthorizationCodeService codes) : ControllerBase
{
    [HttpGet("/api/authorize")]
    public async Task<IActionResult> Describe(string response_type, string client_id, string redirect_uri,
        string? state, string? code_challenge, string? code_challenge_method, string? nonce, string? scope,
        CancellationToken cancellationToken)
    {
        try
        {
            AuthorizeRequest request = await authorize.ResolveAsync(Request, response_type, client_id, redirect_uri,
                state, code_challenge, code_challenge_method, nonce, scope ?? "", cancellationToken);
            return Ok(new
            {
                app = new { name = request.App.Name, description = request.App.Description },
                user = new { displayName = request.User.DisplayName },
                redirectUri = request.RedirectUri,
                state = request.State,
                scope = request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            });
        }
        catch (OAuthException exception)
        {
            return await RedirectOrErrorAsync(redirect_uri, state, exception);
        }
    }

    [HttpPost("/api/authorize")]
    public async Task<IActionResult> Decide([FromBody] DecisionInput input, CancellationToken cancellationToken)
    {
        try
        {
            AuthorizeRequest request = await authorize.ResolveAsync(Request, input.ResponseType ?? "",
                input.ClientId ?? "", input.RedirectUri ?? "", input.State, input.CodeChallenge, null,
                input.Nonce, input.Scope ?? "", cancellationToken);

            if (input.Decision != "approve")
            {
                return Ok(new
                {
                    redirect = RedirectWithError(request.RedirectUri, request.State, OAuthError.AccessDenied,
                        "The user denied the request."),
                });
            }

            HashSet<string> granted = [.. input.Granted ?? []];
            List<Scope> scopes = request.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(granted.Contains)
                .Select(x => ScopeWire.TryParse(x, out Scope parsed) ? parsed : (Scope)(-1))
                .Where(x => (int)x >= 0)
                .ToList();

            if (scopes.Count == 0)
            {
                return Ok(new
                {
                    redirect = RedirectWithError(request.RedirectUri, request.State, OAuthError.InvalidScope,
                        "No scope was approved."),
                });
            }

            PersistenceAuthorization authorization = await authorize.ApproveAsync(request, scopes,
                input.ExternalId, input.BindingLabel, cancellationToken);
            string code = await codes.IssueAsync(request.App, request.User, authorization, request.RedirectUri,
                request.CodeChallenge, request.Nonce, scopes, cancellationToken);

            return Ok(new
            {
                redirect = QueryHelpers.AddQueryString(request.RedirectUri, new Dictionary<string, string?>
                {
                    ["code"] = code,
                    ["state"] = request.State,
                }),
            });
        }
        catch (OAuthException exception)
        {
            return await RedirectOrErrorAsync(input.RedirectUri ?? "", input.State, exception);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            string detail = string.Join(";", exception.Entries.Select(x =>
                $"{x.Metadata.ClrType.Name}:{x.State}:" +
                string.Join(",", x.Properties.Select(p => $"{p.Metadata.Name}={p.OriginalValue}->{p.CurrentValue}"))));
            return StatusCode(500, new { detail, inner = exception.InnerException?.Message });
        }
    }

    public sealed record DecisionInput(string? ResponseType, string? ClientId, string? RedirectUri,
        string? State, string? CodeChallenge, string? Nonce, string? Scope, string? Decision,
        List<string>? Granted, string? ExternalId, string? BindingLabel);

    private async Task<IActionResult> RedirectOrErrorAsync(string redirectUri, string? state,
        OAuthException exception)
    {
        bool registered = await context.Apps
            .AnyAsync(x => x.RedirectUris.Any(uri => uri.Uri == redirectUri));
        return registered
            ? Ok(new { redirect = RedirectWithError(redirectUri, state, exception.Error, exception.Message) })
            : Error((int)exception.StatusCode, exception.Error, exception.Message);
    }

    private static string RedirectWithError(string redirectUri, string? state, string error, string description) =>
        QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?>
        {
            ["error"] = error,
            ["error_description"] = description,
            ["state"] = state,
        });

    private ObjectResult Error(int statusCode, string error, string message) =>
        StatusCode(statusCode, new { error, description = message });
}
