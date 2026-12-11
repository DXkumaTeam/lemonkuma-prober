using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish.Auth;
using Lemonkuma.Prober.Lxns.Auth;
using Microsoft.AspNetCore.Mvc;
using PersistenceUser = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Starts upstream bindings, polls device flows and catches the Lxns redirect.</summary>
[ApiController]
public sealed class ProviderBindingController(
    ProviderAuthorizerResolver authorizers,
    PendingBindingStore pendingBindings,
    ProviderLinkStore store,
    ICurrentUser currentUser) : ControllerBase
{
    [HttpPost("/oauth/bind/{provider}")]
    public async Task<IActionResult> Begin(string provider, CancellationToken cancellationToken)
    {
        if (ProviderIntegrationExtensions.ParseProvider(provider) is not ProberType kind)
        {
            return NotFound();
        }

        UserAccess access = await ResolveUserAsync(cancellationToken);
        if (access.Response is not null)
        {
            return access.Response;
        }

        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        try
        {
            IProviderAuthorizer authorizer = authorizers.Get(kind);
            BindingStart binding = await authorizer.BeginBindingAsync(access.UserId.ToString(),
                form["binding_label"].ToString(), cancellationToken);
            await pendingBindings.PutAsync(access.UserId, kind, binding, cancellationToken);

            return new JsonResult(new
            {
                provider = kind.ToString(),
                verification_uri = binding.VerificationUri,
                verification_uri_complete = binding.VerificationUriComplete,
                user_code = binding.UserCode,
                device_code = binding.DeviceCode,
                subject = binding.Subject,
                state = binding.State,
                expires_in = (int)(binding.ExpiresAt - DateTimeOffset.UtcNow).TotalSeconds,
                interval = (int)binding.Interval.TotalSeconds,
            });
        }
        catch (ProviderDisabledException exception)
        {
            return Disabled(exception);
        }
        catch (Exception exception) when (exception is DfOAuthException or LxnsOAuthException)
        {
            return BadRequest(new { error = "binding_failed", error_description = exception.Message });
        }
    }

    [HttpPost("/oauth/bind/{provider}/poll")]
    public async Task<IActionResult> Poll(string provider, CancellationToken cancellationToken)
    {
        if (ProviderIntegrationExtensions.ParseProvider(provider) is not ProberType kind)
        {
            return NotFound();
        }

        IFormCollection form = await Request.ReadFormAsync(cancellationToken);
        PendingBinding? pending = await pendingBindings.TakeAsync(form["device_code"].ToString(), cancellationToken);
        if (pending is null || pending.Provider != kind)
        {
            return BadRequest(new { error = "unknown_binding", error_description = "Start the binding again." });
        }

        try
        {
            IProviderAuthorizer authorizer = authorizers.Get(kind);
            ProviderBindingState state = await authorizer.PollBindingAsync(pending.Binding, cancellationToken);
            if (state != ProviderBindingState.Completed)
            {
                // Keep the binding alive for the next poll.
                await pendingBindings.PutAsync(pending.UserId, kind, pending.Binding, cancellationToken);
                return new JsonResult(new { state = state.ToString() });
            }

            string subject = pending.Binding.Subject
                ?? throw new InvalidOperationException("Completed binding carried no subject.");
            ProviderToken token = await authorizer.GetAccessTokenAsync(
                new ProviderLink(pending.UserId.ToString(), subject), cancellationToken);

            ProviderLinkState linkState = await authorizer.ProbeAsync(
                new ProviderLink(pending.UserId.ToString(), subject), cancellationToken);
            await store.SaveAsync(pending.UserId, kind, subject, token, linkState, cancellationToken);

            return new JsonResult(new { state = ProviderBindingState.Completed.ToString(), link_state = linkState.ToString() });
        }
        catch (ProviderDisabledException exception)
        {
            return Disabled(exception);
        }
        catch (Exception exception) when (exception is DfOAuthException or LxnsOAuthException)
        {
            return BadRequest(new { error = "binding_failed", error_description = exception.Message });
        }
    }

    [HttpGet("/oauth/callback/lxns")]
    public async Task<IActionResult> LxnsCallback(string? code, string? state, CancellationToken cancellationToken)
    {
        PendingBinding? pending = await pendingBindings.TakeAsync(state, cancellationToken);
        if (pending is null || pending.Provider != ProberType.Lxns)
        {
            return BadRequest(new { error = "unknown_binding", error_description = "Start the binding again." });
        }

        if (string.IsNullOrEmpty(code))
        {
            return BadRequest(new { error = "invalid_request", error_description = "Missing code." });
        }

        try
        {
            if (authorizers.Get(ProberType.Lxns) is not LxnsAuthorizer lxns)
            {
                return Disabled(new ProviderDisabledException("Lxns", "not configured"));
            }

            (string subject, ProviderToken token) = await lxns.CompleteBindingAsync(pending.Binding,
                state!, code, cancellationToken);
            ProviderLinkState linkState = await lxns.ProbeAsync(
                new ProviderLink(pending.UserId.ToString(), subject), cancellationToken);
            await store.SaveAsync(pending.UserId, ProberType.Lxns, subject, token, linkState, cancellationToken);

            return Content(OAuthPages.Message("绑定完成", "可以回到 Lemonkuma 了。"), "text/html; charset=utf-8");
        }
        catch (LxnsOAuthException exception)
        {
            return BadRequest(new { error = "binding_failed", error_description = exception.Message });
        }
    }

    [HttpDelete("/oauth/bind/{provider}")]
    public async Task<IActionResult> Unbind(string provider, CancellationToken cancellationToken)
    {
        if (ProviderIntegrationExtensions.ParseProvider(provider) is not ProberType kind)
        {
            return NotFound();
        }

        UserAccess access = await ResolveUserAsync(cancellationToken);
        if (access.Response is not null)
        {
            return access.Response;
        }

        ProviderLink? link = await store.GetActiveAsync(access.UserId, kind, cancellationToken);
        if (link is not null)
        {
            try
            {
                await authorizers.Get(kind).RevokeAsync(link, cancellationToken);
            }
            catch (ProviderDisabledException)
            {
                // The row still gets marked revoked below.
            }
        }

        bool changed = await store.RevokeAsync(access.UserId, kind, cancellationToken);
        return changed ? NoContent() : NotFound();
    }

    private async Task<UserAccess> ResolveUserAsync(CancellationToken cancellationToken)
    {
        PersistenceUser? user = await currentUser.GetAsync(Request, cancellationToken);
        return user is null
            ? new(Guid.Empty, Unauthorized(new { error = OAuthError.InvalidToken, error_description = "Sign in first." }))
            : new(user.Id, null);
    }

    private IActionResult Disabled(ProviderDisabledException exception) => StatusCode(503, new
    {
        error = "provider_disabled",
        error_description = exception.Message,
    });

    private sealed record UserAccess(Guid UserId, IActionResult? Response);
}
