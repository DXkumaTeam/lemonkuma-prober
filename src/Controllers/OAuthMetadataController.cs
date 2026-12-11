using Lemonkuma.Prober.Authorization.Server;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthMetadataController(IIssuerProvider issuer, SigningKeyService keys,
    IOptions<HostingOptions> hosting) : ControllerBase
{
    [HttpGet("/.well-known/openid-configuration")]
    public IActionResult OpenIdConfiguration() => Document(openid: true);

    [HttpGet("/.well-known/oauth-authorization-server")]
    public IActionResult AuthorizationServer() => Document(openid: false);

    /// <summary>RFC 8414 inserts the issuer's path before the well-known name; accept that spelling.</summary>
    [HttpGet("/.well-known/oauth-authorization-server/{**suffix}")]
    public IActionResult AuthorizationServerAtPath(string suffix)
    {
        string configured = hosting.Value.PathBase?.Trim('/') ?? "";
        return string.Equals(suffix.Trim('/'), configured, StringComparison.OrdinalIgnoreCase)
            ? Document(openid: false)
            : NotFound();
    }

    [HttpGet("/.well-known/jwks.json")]
    public async Task<IActionResult> Jwks(CancellationToken cancellationToken) =>
        Content(await keys.GetJwksJsonAsync(cancellationToken), "application/json");

    private IActionResult Document(bool openid)
    {
        string baseUrl = issuer.Get(Request);
        string frontend = hosting.Value.FrontendBaseUrl?.TrimEnd('/') ?? baseUrl;
        string[] grantTypes =
            ["authorization_code", "refresh_token", "urn:ietf:params:oauth:grant-type:device_code", "on-behalf-of"];
        string[] authMethods = ["client_secret_basic", "client_secret_post", "none"];

        object document = openid
            ? new
            {
                issuer = baseUrl,
                authorization_endpoint = $"{frontend}/authorize",
                token_endpoint = $"{baseUrl}/oauth/token",
                device_authorization_endpoint = $"{baseUrl}/oauth/device_authorization",
                jwks_uri = $"{baseUrl}/.well-known/jwks.json",
                revocation_endpoint = $"{baseUrl}/oauth/revoke",
                userinfo_endpoint = $"{baseUrl}/oauth/userinfo",
                response_types_supported = new[] { "code" },
                grant_types_supported = grantTypes,
                token_endpoint_auth_methods_supported = authMethods,
                code_challenge_methods_supported = new[] { "S256" },
                scopes_supported = ScopeWire.All,
                subject_types_supported = new[] { "public" },
                id_token_signing_alg_values_supported = new[] { "RS256" },
            }
            : new
            {
                issuer = baseUrl,
                authorization_endpoint = $"{frontend}/authorize",
                token_endpoint = $"{baseUrl}/oauth/token",
                device_authorization_endpoint = $"{baseUrl}/oauth/device_authorization",
                jwks_uri = $"{baseUrl}/.well-known/jwks.json",
                revocation_endpoint = $"{baseUrl}/oauth/revoke",
                response_types_supported = new[] { "code" },
                grant_types_supported = grantTypes,
                token_endpoint_auth_methods_supported = authMethods,
                code_challenge_methods_supported = new[] { "S256" },
                scopes_supported = ScopeWire.All,
            };

        return Content(System.Text.Json.JsonSerializer.Serialize(document), "application/json");
    }
}
