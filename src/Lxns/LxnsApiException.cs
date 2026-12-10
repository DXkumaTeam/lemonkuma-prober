using System.Net;

namespace Lemonkuma.Prober.Lxns;

public enum LxnsApiError
{
    Other,
    Unauthorized,
    Forbidden,
    PermissionDisabled,
    RateLimited,
}

public sealed class LxnsApiException(LxnsApiError kind, string message, HttpStatusCode statusCode)
    : HttpRequestException(message, null, statusCode)
{
    public LxnsApiError Kind { get; } = kind;
}
