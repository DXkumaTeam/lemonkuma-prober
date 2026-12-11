using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.IdentityModel.Tokens;

namespace Lemonkuma.Prober.Authorization.Server;

public static class AccessItems
{
    public const string Key = "lemonkuma.access";
}

/// <summary>Validates a Bearer OAuth token or personal token, checks the scope and bills quotas.</summary>
public sealed class BearerAuthService(
    AccessTokenService tokens,
    PersonalTokenService personal,
    PersonalRateLimiter rateLimiter,
    QuotaService quotas,
    IIssuerProvider issuer,
    ILogger<BearerAuthService> logger)
{
    private static readonly IReadOnlyList<Scope> AllScopes =
        [Scope.ProfileRead, Scope.RecordsRead, Scope.RecordsWrite, Scope.SyncTrigger];

    public async Task<AccessTokenInfo?> AuthenticateAsync(HttpContext context, Scope? required,
        CancellationToken cancellationToken = default)
    {
        AccessTokenInfo? info = await IdentifyAsync(context, cancellationToken);
        if (info is null)
        {
            // IdentifyAsync may already have written a rate-limit response.
            if (!context.Response.HasStarted)
            {
                Fail(context, 401, OAuthError.InvalidToken, "The access token is missing or invalid.");
            }

            return null;
        }

        if (required is Scope scope && !info.Scopes.Contains(scope))
        {
            context.Response.Headers.WWWAuthenticate =
                $"Bearer error=\"insufficient_scope\" scope=\"{ScopeWire.ToWire(scope)}\"";
            Fail(context, 403, "insufficient_scope", $"The {ScopeWire.ToWire(scope)} scope is required.");
            return null;
        }

        try
        {
            if (info.Kind == AccessKind.OAuth)
            {
                await quotas.ConsumeDataAsync(info.App!, info.User.Id, cancellationToken);
            }
        }
        catch (OAuthException exception)
        {
            context.Response.Headers.RetryAfter = "60";
            Fail(context, (int)exception.StatusCode, exception.Error, exception.Message);
            return null;
        }

        context.Items[AccessItems.Key] = info;
        return info;
    }

    /// <summary>Resolves the caller without scope checks or billing; used by userinfo.</summary>
    public async Task<AccessTokenInfo?> IdentifyAsync(HttpContext context,
        CancellationToken cancellationToken = default)
    {
        string header = context.Request.Headers.Authorization.ToString();
        string? bearer = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? header["Bearer ".Length..].Trim()
            : null;

        if (bearer is not null && bearer.StartsWith("lpt_", StringComparison.Ordinal))
        {
            (User User, DateTimeOffset _)? personalToken = await personal.ValidateAsync(bearer, cancellationToken);
            if (personalToken is not { } found)
            {
                return null;
            }

            if (!rateLimiter.TryAcquire(found.User.Id))
            {
                context.Response.Headers.RetryAfter = "60";
                Fail(context, 429, OAuthError.SlowDown, "The personal token rate limit is exhausted.");
                return null;
            }

            return new(found.User, null, null, AllScopes, AccessKind.PersonalToken);
        }

        return bearer is null
            ? null
            : await tokens.ValidateAsync(bearer, issuer.Get(context.Request), cancellationToken);
    }

    private void Fail(HttpContext context, int status, string error, string description)
    {
        if (status == 401)
        {
            context.Response.Headers.WWWAuthenticate = $"Bearer error=\"{error}\"";
        }

        context.Response.StatusCode = status;

        if (context.Request.Path.StartsWithSegments("/mcp"))
        {
            int code = status switch
            {
                401 => -32001,
                403 => -32002,
                429 => -32003,
                _ => -32603,
            };
            Log(context, code.ToString(), error);
            context.Response.WriteAsJsonAsync(new
            {
                jsonrpc = "2.0",
                id = (object?)null,
                error = new { code, message = description },
            }).GetAwaiter().GetResult();
            return;
        }

        if (ApiErrorPaths.IsDataPath(context.Request.Path))
        {
            string code = status switch
            {
                401 => ApiErrorCodes.Unauthenticated,
                403 => ApiErrorCodes.Forbidden,
                429 => ApiErrorCodes.RateLimited,
                _ => ApiErrorCodes.UpstreamError,
            };
            Log(context, code, error);
            ApiErrors.Write(context, status, code, description);
            return;
        }

        Log(context, error, error);
        context.Response.WriteAsJsonAsync(new { error, error_description = description })
            .GetAwaiter().GetResult();
    }

    /// <summary>Mirrors the middleware's warning, with the request id the data body carries.</summary>
    private void Log(HttpContext context, string code, string error) =>
        logger.LogWarning("API error {Code} ({Error}) for {Path} (request {RequestId})",
            code, error, context.Request.Path, context.TraceIdentifier);

    public static AccessTokenInfo Require(HttpContext context) =>
        context.Items[AccessItems.Key] as AccessTokenInfo
        ?? throw new InvalidOperationException("BearerAuthService did not run for this endpoint.");
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireScopeAttribute(Scope scope) : Attribute, IFilterFactory
{
    public bool IsReusable => true;

    public IFilterMetadata CreateInstance(IServiceProvider serviceProvider) =>
        new RequireScopeFilter(scope);

    private sealed class RequireScopeFilter(Scope scope) : IAsyncAuthorizationFilter
    {
        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            BearerAuthService auth = context.HttpContext.RequestServices.GetRequiredService<BearerAuthService>();
            AccessTokenInfo? info = await auth.AuthenticateAsync(context.HttpContext, scope,
                context.HttpContext.RequestAborted);
            if (info is null)
            {
                context.Result = new EmptyResult();
            }
        }
    }
}
