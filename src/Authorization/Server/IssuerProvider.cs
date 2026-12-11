using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Server;

public interface IIssuerProvider
{
    string Get(HttpRequest request);
}

/// <summary>Fixed issuer from configuration when deployed behind a proxy, request-derived otherwise.</summary>
public sealed class IssuerProvider(IOptions<OAuthOptions> options) : IIssuerProvider
{
    public string Get(HttpRequest request) =>
        options.Value.Issuer ?? $"{request.Scheme}://{request.Host}{request.PathBase}";
}
