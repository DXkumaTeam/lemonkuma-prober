using System.Net;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>
/// Categorises a non-2xx DivingFish response so callers can react to it: re-exchange a token on
/// <see cref="Unauthorized"/>, prompt for consent on <see cref="AgreementRequired"/>, back off on
/// <see cref="RateLimited"/>. The Bearer endpoints use distinct status codes for these, which the
/// old Developer-Token endpoints did not.
/// </summary>
public enum DfErrorKind
{
    Other,
    Unauthorized,
    Forbidden,
    ScopeMissing,
    AgreementRequired,
    UserGone,
    RateLimited,
}

public sealed class DfApiException(
    DfErrorKind kind,
    string message,
    HttpStatusCode statusCode,
    Exception? innerException = null)
    : HttpRequestException(message, innerException, statusCode)
{
    public DfErrorKind Kind { get; } = kind;
}
