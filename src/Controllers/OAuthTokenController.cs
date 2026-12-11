using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using PersistenceUser = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthTokenController(
    ProberDbContext context,
    ClientAuthenticator clients,
    TokenGrantService grants,
    DeviceCodeService devices,
    AccessTokenService tokens,
    GrantStore grantStore,
    BearerAuthService auth,
    IIssuerProvider issuer,
    ICurrentUser currentUser,
    UserDirectory users,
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
            if (!options.Value.ThirdPartyAppsEnabled)
            {
                throw new OAuthException(HttpStatusCode.Unauthorized, OAuthError.UnauthorizedClient,
                    "Third-party apps are disabled on this instance.");
            }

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
            if (!options.Value.ThirdPartyAppsEnabled)
            {
                throw new OAuthException(HttpStatusCode.Unauthorized, OAuthError.UnauthorizedClient,
                    "Third-party apps are disabled on this instance.");
            }

            IReadOnlyList<Scope> requested = ScopeWire.ParseRequested(form["scope"].ToString());
            IReadOnlyList<Scope> granted = ScopeWire.Grant(app, requested);
            if (granted.Count == 0)
            {
                throw OAuthException.InvalidScope("No granted scope remains for this request.");
            }

            string baseUrl = issuer.Get(Request);
            string? requestedRef = form["subject_ref"];
            string? subjectRef;
            if (!string.IsNullOrWhiteSpace(requestedRef))
            {
                if (!IsSubjectRef(requestedRef))
                {
                    throw OAuthException.InvalidRequest("subject_ref must be ref:<64 lowercase hex>.");
                }

                // Authorizations store the bare hash; on-behalf-of re-adds the ref: kind when resolving.
                subjectRef = requestedRef[4..];
            }
            else
            {
                string? externalId = form["external_id"];
                subjectRef = string.IsNullOrWhiteSpace(externalId)
                    ? null
                    : UserDirectory.RefFor(app.ClientId, externalId);
            }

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

            // on-behalf-of issues no refresh token, so an app unbinding a user has no token to hand
            // in. A subject revokes the app's whole authorization; absent means "already gone".
            if (string.IsNullOrEmpty(presented))
            {
                string subject = form["subject"].ToString();
                if (string.IsNullOrEmpty(subject))
                {
                    subject = form["subject_ref"].ToString();
                }

                if (!string.IsNullOrEmpty(subject))
                {
                    PersistenceAuthorization? authorization = await users.ResolveAsync(app, subject, cancellationToken);
                    if (authorization is not null)
                    {
                        await grantStore.RevokeAsync(authorization, cancellationToken);
                    }

                    return Ok();
                }
            }

            string hint = form["token_type_hint"].ToString();

            // Hint orders the attempt; RFC 7009 asks for a fallback when the guess is wrong.
            bool changed = hint is "access_token"
                ? await RevokeAccessAsync(presented, app, cancellationToken)
                : await RevokeRefreshAsync(presented, app, cancellationToken);
            changed |= hint is "access_token"
                ? await RevokeRefreshAsync(presented, app, cancellationToken)
                : await RevokeAccessAsync(presented, app, cancellationToken);

            _ = changed;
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
        AccessTokenInfo? info = await auth.IdentifyAsync(HttpContext, cancellationToken);

        if (info is null)
        {
            // IdentifyAsync already answered for a rate-limited personal token.
            if (Response.HasStarted)
            {
                return new EmptyResult();
            }

            Response.Headers.WWWAuthenticate = $"Bearer error=\"{OAuthError.InvalidToken}\"";
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Invalid access token." });
        }

        return new JsonResult(new
        {
            sub = info.User.Id,
            username = info.User.DisplayName,
            client_id = info.App?.ClientId ?? "personal",
            scope = ScopeWire.Canonicalize(info.Scopes),
        });
    }

    private async Task<bool> RevokeRefreshAsync(string presented, App app,
        CancellationToken cancellationToken)
    {
        RefreshToken? refresh = await context.RefreshTokens
            .Include(x => x.Authorization)
            .SingleOrDefaultAsync(x => x.TokenHash == TokenHasher.Hash(presented), cancellationToken);

        if (refresh?.Authorization is null || refresh.Authorization.AppId != app.Id)
        {
            return false;
        }

        if (refresh.RevokedAt is null)
        {
            refresh.RevokedAt = time.GetUtcNow();
            refresh.Authorization.Version++;
            await context.SaveChangesAsync(cancellationToken);
        }

        return true;
    }

    private async Task<bool> RevokeAccessAsync(string presented, App app,
        CancellationToken cancellationToken)
    {
        AccessTokenInfo? info = await tokens.ValidateAsync(presented, issuer.Get(Request), cancellationToken);
        if (info is null || info.App is null || info.App.Id != app.Id)
        {
            return false;
        }

        await grantStore.RevokeAsync(info.Authorization!, cancellationToken);
        return true;
    }

    /// <summary>The settings page revokes a whole app authorization and its tokens.</summary>
    [HttpPost("/oauth/authorizations/revoke")]
    public async Task<IActionResult> RevokeAuthorization(CancellationToken cancellationToken)
    {
        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        if (user is null)
        {
            return Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Sign in first." });
        }

        PersistenceAuthorization? authorization = await context.Authorizations
            .SingleOrDefaultAsync(x => x.UserId == user.Id && x.App!.ClientId == form["client_id"].ToString(),
                cancellationToken);

        if (authorization is not null)
        {
            await grantStore.RevokeAsync(authorization, cancellationToken);
        }

        return Ok();
    }

    /// <summary>Exactly <c>ref:</c> plus 64 lowercase hex characters; on-behalf-of later resolves the
    /// same ref inside the same app, so the app cannot be spoofed.</summary>
    private static bool IsSubjectRef(string value)
    {
        if (value.Length != 68 || !value.StartsWith("ref:", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char c in value.AsSpan(4))
        {
            if (c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))
            {
                return false;
            }
        }

        return true;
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
