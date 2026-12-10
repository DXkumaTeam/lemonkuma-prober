using System.Net;

namespace Lemonkuma.Prober.Lxns.Auth;

public enum LxnsOAuthError
{
    Other,
    InvalidClient,
    InvalidRequest,
    InvalidGrant,
    UnsupportedGrantType,
    ServerError,
}

public sealed class LxnsOAuthException(LxnsOAuthError kind, string error, string? description, HttpStatusCode statusCode)
    : HttpRequestException(description ?? error, null, statusCode)
{
    public LxnsOAuthError Kind { get; } = kind;

    public string Error { get; } = error;

    public static LxnsOAuthException From(string error, string? description, HttpStatusCode statusCode) =>
        new(error switch
        {
            "invalid_client" => LxnsOAuthError.InvalidClient,
            "invalid_request" => LxnsOAuthError.InvalidRequest,
            "invalid_grant" => LxnsOAuthError.InvalidGrant,
            "unsupported_grant_type" => LxnsOAuthError.UnsupportedGrantType,
            "server_error" => LxnsOAuthError.ServerError,
            _ => LxnsOAuthError.Other,
        }, error, description, statusCode);
}
