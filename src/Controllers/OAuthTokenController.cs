using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Net;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthTokenController(
    ProberDbContext context,
    ClientAuthenticator clients,
    TokenGrantService grants,
    DeviceCodeService devices,
    AccessTokenService tokens,
    GrantStore grantStore,
    IIssuerProvider issuer,
    TimeProvider time,
    IOptions<OAuthOptions> options) : ControllerBase
{
    [HttpPost("/oauth/token")]
    public async Task<IActionResult> Token(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        try
        {
            App app = await clients.AuthenticateAsync(Request, form, cancellationToken);
            TokenResponse response = await grants.HandleAsync(form["grant_type"].ToString(), app, form,
                issuer.Get(Request), cancellationToken);

            Dictionary<string, object?> body = new()
            {
                ["access_token"] = response.AccessToken,
                ["token_type"] = "Bearer",
                ["expires_in"] = response.ExpiresIn,
                ["scope"] = response.Scope,
            };

            // The refresh token is issued inside the pair; the grant returned it when relevant.
            if (response.RefreshToken is not null)
            {
                body["refresh_token"] = response.RefreshToken;
            }

            return new JsonResult(body);
        }
        catch (OAuthException exception)
        {
            return Error(exception);
        }
    }

    [HttpPost("/oauth/device_authorization")]
    public async Task<IActionResult> DeviceAuthorization(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        try
        {
            App app = await clients.AuthenticateAsync(Request, form, cancellationToken);
            IReadOnlyList<Scope> requested = ScopeWire.ParseRequested(form["scope"].ToString());
            IReadOnlyList<Scope> granted = ScopeWire.Grant(app, requested);
            if (granted.Count == 0)
            {
                throw OAuthException.InvalidScope("No granted scope remains for this request.");
            }

            string baseUrl = issuer.Get(Request);
            string? externalId = form["external_id"];
            string? subjectRef = string.IsNullOrWhiteSpace(externalId)
                ? null
                : UserDirectory.RefFor(app.ClientId, externalId);

            DeviceCodeCreation creation = devices.Create(app, granted, $"{baseUrl}/oauth/device",
                form["binding_label"], subjectRef);
            context.DeviceCodes.Add(creation.Row);
            await context.SaveChangesAsync(cancellationToken);

            Dictionary<string, object?> body = new()
            {
                ["device_code"] = creation.DeviceCode,
                ["user_code"] = creation.Row.UserCode,
                ["verification_uri"] = creation.VerificationUri,
                ["verification_uri_complete"] = creation.VerificationUriComplete,
                ["expires_in"] = (int)options.Value.DeviceCodeLifetime.TotalSeconds,
                ["interval"] = creation.Row.Interval,
            };
            if (!string.IsNullOrEmpty(creation.Row.BindingLabel))
            {
                body["binding_label"] = creation.Row.BindingLabel;
            }

            if (subjectRef is not null)
            {
                body["subject_ref"] = subjectRef;
            }

            return new JsonResult(body);
        }
        catch (OAuthException exception)
        {
            return Error(exception);
        }
    }

    [HttpPost("/oauth/revoke")]
    public async Task<IActionResult> Revoke(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        try
        {
            App app = await clients.AuthenticateAsync(Request, form, cancellationToken);
            string presented = form["token"].ToString();
            string hint = form["token_type_hint"].ToString();

            await RevokeRefreshAsync(presented, app, hint, cancellationToken);
            await RevokeAccessAsync(presented, app, hint, cancellationToken);
            return Ok();
        }
        catch (OAuthException exception)
        {
            return Error(exception);
        }
    }

    [HttpGet("/oauth/userinfo")]
    [HttpPost("/oauth/userinfo")]
    public async Task<IActionResult> UserInfo(CancellationToken cancellationToken)
    {
        string header = Request.Headers.Authorization.ToString();
        string? bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header["Bearer ".Length..].Trim()
            : null;

        AccessTokenInfo? info = bearer is null
            ? null
            : await tokens.ValidateAsync(bearer, issuer.Get(Request), cancellationToken);

        if (info is null)
        {
            Response.Headers.WWWAuthenticate = $"Bearer error=\"{OAuthError.InvalidToken}\"";
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Invalid access token." });
        }

        return new JsonResult(new        {
            sub = info.User.Id,
            username = info.User.DisplayName,
            client_id = info.App.ClientId,
            scope = ScopeWire.Canonicalize(info.Scopes),
        });
    }

    private async Task RevokeRefreshAsync(string presented, App app, string hint,
        CancellationToken cancellationToken)
    {
        if (hint is "access_token")
        {
            return;
        }

        RefreshToken? refresh = await context.RefreshTokens
            .Include(x => x.Authorization)
            .SingleOrDefaultAsync(x => x.TokenHash == TokenHasher.Hash(presented), cancellationToken);

        if (refresh?.Authorization is null || refresh.Authorization.AppId != app.Id)
        {
            return;
        }

        if (refresh.RevokedAt is null)
        {
            refresh.RevokedAt = time.GetUtcNow();
            await context.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task RevokeAccessAsync(string presented, App app, string hint,
        CancellationToken cancellationToken)
    {
        if (hint is "refresh_token")
        {
            return;
        }

        AccessTokenInfo? info = await tokens.ValidateAsync(presented, issuer.Get(Request), cancellationToken);
        if (info is null || info.App.Id != app.Id)
        {
            return;
        }

        await grantStore.RevokeAsync(info.Authorization, cancellationToken);
    }

    private IActionResult Error(OAuthException exception)
    {
        if (exception.StatusCode == HttpStatusCode.Unauthorized)
        {
            Response.Headers.WWWAuthenticate = "Basic realm=\"oauth\"";
        }

        return StatusCode((int)exception.StatusCode,
            new { error = exception.Error, error_description = exception.Message });
    }
}
