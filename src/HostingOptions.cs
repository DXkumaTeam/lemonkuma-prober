namespace Lemonkuma.Prober;

/// <summary>Reverse-proxy deployment shape: the external path prefix and whether forwarded headers are trusted.</summary>
public sealed class HostingOptions
{
    /// <summary>Path the proxy mounts the app under (e.g. <c>/v1</c>); empty at the domain root.</summary>
    public string? PathBase { get; set; }

    /// <summary>Trust <c>X-Forwarded-*</c> from any peer; otherwise only loopback proxies are trusted.</summary>
    public bool TrustAnyProxy { get; set; }

    /// <summary>
    /// Base the browser-facing pages (consent, device, console) are served from; defaults to the
    /// issuer base when the frontend shares it.
    /// </summary>
    public string? FrontendBaseUrl { get; set; }

    /// <summary><see cref="FrontendBaseUrl"/> normalized: blank counts as unset, no trailing slash.</summary>
    public string? FrontendBase =>
        string.IsNullOrWhiteSpace(FrontendBaseUrl) ? null : FrontendBaseUrl.TrimEnd('/');
}
