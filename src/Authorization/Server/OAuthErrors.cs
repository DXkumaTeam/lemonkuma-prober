using System.Net;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>RFC 6749/7009/8628 error codes plus <c>consent_required</c>; nothing invented.</summary>
public static class OAuthError
{
    public const string InvalidRequest = "invalid_request";
    public const string InvalidClient = "invalid_client";
    public const string InvalidGrant = "invalid_grant";
    public const string UnauthorizedClient = "unauthorized_client";
    public const string UnsupportedGrantType = "unsupported_grant_type";
    public const string UnsupportedResponseType = "unsupported_response_type";
    public const string InvalidScope = "invalid_scope";
    public const string AccessDenied = "access_denied";
    public const string AuthorizationPending = "authorization_pending";
    public const string SlowDown = "slow_down";
    public const string ExpiredToken = "expired_token";
    public const string InvalidToken = "invalid_token";
    public const string ConsentRequired = "consent_required";
    public const string ServerError = "server_error";
}

public sealed class OAuthException(HttpStatusCode statusCode, string error, string description) : Exception(description)
{
    public HttpStatusCode StatusCode { get; } = statusCode;
    public string Error { get; } = error;

    public static OAuthException InvalidRequest(string description) =>
        new(HttpStatusCode.BadRequest, OAuthError.InvalidRequest, description);

    public static OAuthException InvalidScope(string description) =>
        new(HttpStatusCode.BadRequest, OAuthError.InvalidScope, description);

    public static OAuthException InvalidGrant(string description) =>
        new(HttpStatusCode.BadRequest, OAuthError.InvalidGrant, description);

    public static OAuthException InvalidClient(string description) =>
        new(HttpStatusCode.Unauthorized, OAuthError.InvalidClient, description);

    public static OAuthException Unauthorized() =>
        new(HttpStatusCode.Unauthorized, OAuthError.InvalidToken, "The access token is missing or invalid.");
}
