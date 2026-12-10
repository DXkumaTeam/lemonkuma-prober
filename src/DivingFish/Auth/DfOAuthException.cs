using System.Net;

namespace Lemonkuma.Prober.DivingFish.Auth;

public enum DfOAuthError
{
    Other,
    InvalidClient,
    UnauthorizedClient,
    InvalidScope,
    InvalidRequest,
    ConsentRequired,
    AuthorizationPending,
    SlowDown,
    AccessDenied,
    ExpiredToken,
    InvalidGrant,
}

/// <summary>
/// An error from the authorization server. <see cref="DfOAuthError.ConsentRequired"/> and
/// <see cref="DfOAuthError.SlowDown"/> are control flow, not failures.
/// </summary>
public sealed class DfOAuthException(DfOAuthError kind, string error, string? description, HttpStatusCode statusCode)
    : HttpRequestException(description ?? error, null, statusCode)
{
    public DfOAuthError Kind { get; } = kind;

    public string Error { get; } = error;

    public static DfOAuthException From(string error, string? description, HttpStatusCode statusCode) =>
        new(Classify(error, description), error, description, statusCode);

    private static DfOAuthError Classify(string error, string? description) => error switch
    {
        "invalid_client" => DfOAuthError.InvalidClient,
        "unauthorized_client" => DfOAuthError.UnauthorizedClient,
        "invalid_scope" => DfOAuthError.InvalidScope,
        "invalid_request" => DfOAuthError.InvalidRequest,
        "invalid_grant" => DfOAuthError.InvalidGrant,
        "authorization_pending" => DfOAuthError.AuthorizationPending,
        "slow_down" => DfOAuthError.SlowDown,
        "access_denied" => DfOAuthError.AccessDenied,
        "expired_token" => DfOAuthError.ExpiredToken,
        "consent_required" => DfOAuthError.ConsentRequired,
        _ when description?.Contains("scope not granted", StringComparison.Ordinal) == true =>
            DfOAuthError.ConsentRequired,
        _ => DfOAuthError.Other,
    };
}
