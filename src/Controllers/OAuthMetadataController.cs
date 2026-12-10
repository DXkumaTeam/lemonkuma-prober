using Lemonkuma.Prober.Authorization.Server;
using Microsoft.AspNetCore.Mvc;

namespace Lemonkuma.Prober.Controllers;

[ApiController]
public sealed class OAuthMetadataController(IIssuerProvider issuer, SigningKeyService keys) : ControllerBase
{
    [HttpGet("/.well-known/openid-configuration")]
    public IActionResult OpenIdConfiguration() => Document(openid: true);

    [HttpGet("/.well-known/oauth-authorization-server")]
    public IActionResult AuthorizationServer() => Document(openid: false);

    [HttpGet("/.well-known/jwks.json")]
    public async Task<IActionResult> Jwks(CancellationToken cancellationToken) =>
        Content(await keys.GetJwksJsonAsync(cancellationToken), "application/json");

    private IActionResult Document(bool openid)
    {
        string baseUrl = issuer.Get(Request);
        string[] grantTypes =
            ["authorization_code", "refresh_token", "urn:ietf:params:oauth:grant-type:device_code", "on-behalf-of"];
        string[] authMethods = ["client_secret_basic", "client_secret_post", "none"];

        object document = openid
            ? new
            {
                issuer = baseUrl,
                authorization_endpoint = $"{baseUrl}/oauth/authorize",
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
                authorization_endpoint = $"{baseUrl}/oauth/authorize",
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
