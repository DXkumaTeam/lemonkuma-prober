using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Lxns.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class LxnsAuthorizerTests
{
    private const string ClientId = "lemonkuma-client";

    private const string DiscoveryJson = """
        {
          "issuer": "https://maimai.lxns.net",
          "authorization_endpoint": "https://maimai.lxns.net/oauth/authorize",
          "token_endpoint": "https://maimai.lxns.net/api/v0/oauth/token",
          "userinfo_endpoint": "https://maimai.lxns.net/api/v0/oauth/userinfo",
          "jwks_uri": "https://maimai.lxns.net/.well-known/jwks.json"
        }
        """;

    private sealed class MutableTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static (RSA Rsa, string Jwks) CreateKey()
    {
        RSA rsa = RSA.Create(2048);
        RSAParameters parameters = rsa.ExportParameters(false);
        string jwks = $$"""
            {"keys":[{"kty":"RSA","use":"sig","alg":"RS256","kid":"k1","n":"{{Base64Url.EncodeToString(parameters.Modulus!)}}","e":"{{Base64Url.EncodeToString(parameters.Exponent!)}}"}]}
            """;
        return (rsa, jwks);
    }

    private static string Sign(RSA rsa, string nonce, string subject = "u-123", string audience = ClientId)
    {
        JsonWebTokenHandler handler = new();
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://maimai.lxns.net",
            Audience = audience,
            Claims = new Dictionary<string, object> { ["sub"] = subject, ["nonce"] = nonce },
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new(new RsaSecurityKey(rsa) { KeyId = "k1" }, SecurityAlgorithms.RsaSha256),
        });
    }

    private static string TokenJson(string? idToken, string accessToken = "access-1",
        string? refreshToken = "refresh-1") =>
        $$"""{"access_token":"{{accessToken}}","expires_in":900,"refresh_token":"{{refreshToken}}","id_token":"{{idToken}}"}""";

    private sealed record Fixture(LxnsAuthorizer Authorizer, RecordingHandler Handler);

    private static Fixture CreateFixture() => CreateFixtureWith(TimeProvider.System);

    private static Fixture CreateFixtureWith(TimeProvider timeProvider)
    {
        RecordingHandler handler = new();
        LxnsOAuthOptions options = new()
        {
            ClientId = ClientId,
            ClientSecret = "secret",
            RedirectUri = new("https://lemonkuma.test/callback"),
        };
        LxnsOAuthClient oauth = new(options, handler, timeProvider);
        return new(new LxnsAuthorizer(oauth, options, timeProvider), handler);
    }

    private static async Task<(BindingStart Binding, Fixture Fixture, string Subject)> BindAsync(
        MutableTimeProvider? timeProvider = null)
    {
        (RSA rsa, string jwks) = CreateKey();
        RecordingHandler handler = new();
        LxnsOAuthOptions options = new()
        {
            ClientId = ClientId,
            ClientSecret = "secret",
            RedirectUri = new("https://lemonkuma.test/callback"),
        };
        LxnsOAuthClient oauth = new(options, handler, timeProvider);
        LxnsAuthorizer authorizer = new(oauth, options, timeProvider);

        handler.Respond(json: DiscoveryJson);
        BindingStart binding = await authorizer.BeginBindingAsync("user-1", "label");
        handler.Respond(json: TokenJson(Sign(rsa, binding.Nonce!)));
        handler.Respond(json: jwks);

        (string subject, _) = await authorizer.CompleteBindingAsync(binding, binding.State!, "the-code");
        return (binding, new Fixture(authorizer, handler), subject);
    }

    [Fact]
    public async Task BeginBindingBuildsPkceUrlAndKeepsState()
    {
        Fixture fixture = CreateFixture();
        fixture.Handler.Respond(json: DiscoveryJson);

        BindingStart binding = await fixture.Authorizer.BeginBindingAsync("user-1", "label");

        string query = Uri.UnescapeDataString(binding.VerificationUri);
        Assert.Contains("response_type=code", query);
        Assert.Contains($"client_id={ClientId}", query);
        Assert.Contains("code_challenge_method=S256", query);
        Assert.Contains("redirect_uri=https://lemonkuma.test/callback", query);
        Assert.Contains("scope=openid read_player", query);
        Assert.StartsWith("https://maimai.lxns.net/oauth/authorize?", binding.VerificationUri);
        Assert.NotNull(binding.State);
        Assert.NotNull(binding.CodeVerifier);
        Assert.NotNull(binding.Nonce);
    }

    [Fact]
    public async Task CompleteBindingReturnsSubjectAndCachesToken()
    {
        (_, Fixture fixture, string subject) = await BindAsync();

        Assert.Equal("sub:u-123", subject);
        RecordingHandler handler = fixture.Handler;
        ProviderToken token = await fixture.Authorizer.GetAccessTokenAsync(new("user-1", subject));
        Assert.Equal("access-1", token.AccessToken);
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task WrongStateIsRejectedBeforeExchange()
    {
        RecordingHandler handler = new();
        LxnsOAuthOptions options = new()
        {
            ClientId = ClientId,
            ClientSecret = "secret",
            RedirectUri = new("https://lemonkuma.test/callback"),
        };
        LxnsAuthorizer authorizer = new(new LxnsOAuthClient(options, handler), options);
        handler.Respond(json: DiscoveryJson);
        BindingStart binding = await authorizer.BeginBindingAsync("user-1", "label");

        LxnsOAuthException exception = await Assert.ThrowsAsync<LxnsOAuthException>(
            () => authorizer.CompleteBindingAsync(binding, "wrong-state", "code"));

        Assert.Equal(LxnsOAuthError.InvalidRequest, exception.Kind);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ExpiredBindingIsRejected()
    {
        MutableTimeProvider time = new();
        Fixture fixture = CreateFixtureWith(time);
        fixture.Handler.Respond(json: DiscoveryJson);
        BindingStart binding = await fixture.Authorizer.BeginBindingAsync("user-1", "label");

        time.Now = time.Now.AddMinutes(11);

        LxnsOAuthException exception = await Assert.ThrowsAsync<LxnsOAuthException>(
            () => fixture.Authorizer.CompleteBindingAsync(binding, binding.State!, "code"));
        Assert.Equal("expired_binding", exception.Error);
    }

    [Fact]
    public async Task NonceMismatchIsRejected()
    {
        (RSA rsa, string jwks) = CreateKey();
        RecordingHandler handler = new();
        LxnsOAuthOptions options = new()
        {
            ClientId = ClientId,
            ClientSecret = "secret",
            RedirectUri = new("https://lemonkuma.test/callback"),
        };
        LxnsAuthorizer authorizer = new(new LxnsOAuthClient(options, handler), options);
        handler.Respond(json: DiscoveryJson);
        BindingStart binding = await authorizer.BeginBindingAsync("user-1", "label");
        handler.Respond(json: TokenJson(Sign(rsa, "other-nonce")));
        handler.Respond(json: jwks);

        LxnsOAuthException exception = await Assert.ThrowsAsync<LxnsOAuthException>(
            () => authorizer.CompleteBindingAsync(binding, binding.State!, "code"));

        Assert.Equal("nonce_mismatch", exception.Error);
    }

    [Fact]
    public async Task ExpiredAccessTokenIsRefreshedAndRotated()
    {
        MutableTimeProvider time = new();
        (_, Fixture fixture, string subject) = await BindAsync(time);
        ProviderLink link = new("user-1", subject);
        fixture.Handler.Respond(json: DiscoveryJson);
        fixture.Handler.Respond(json: TokenJson(null, "access-2", "refresh-2"));

        time.Now = time.Now.AddMinutes(16);
        ProviderToken token = await fixture.Authorizer.GetAccessTokenAsync(link);

        Assert.Equal("access-2", token.AccessToken);
        Assert.Contains("refresh_token", fixture.Handler.Requests[^1].Body);
        Assert.Contains("refresh-1", fixture.Handler.Requests[^1].Body);
        ProviderToken again = await fixture.Authorizer.GetAccessTokenAsync(link);
        Assert.Same(token, again);
    }

    [Fact]
    public async Task StoredRefreshTokenIsUsedWhenTheCacheIsCold()
    {
        MutableTimeProvider time = new();
        Fixture fixture = CreateFixtureWith(time);
        fixture.Handler.Respond(json: DiscoveryJson);
        fixture.Handler.Respond(json: TokenJson(null, "access-restored", "refresh-restored"));

        ProviderToken token = await fixture.Authorizer.GetAccessTokenAsync(
            new("user-1", "sub:u-123", "refresh-stored"));

        Assert.Equal("access-restored", token.AccessToken);
        Assert.Contains("refresh-stored", fixture.Handler.Requests[^1].Body);
        Assert.Contains("refresh_token", fixture.Handler.Requests[^1].Body);
    }

    [Fact]
    public async Task InvalidGrantOnRefreshNeedsBinding()
    {
        MutableTimeProvider time = new();
        (_, Fixture fixture, string subject) = await BindAsync(time);
        fixture.Handler.Respond(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");

        time.Now = time.Now.AddMinutes(16);
        ProviderLinkState state = await fixture.Authorizer.ProbeAsync(new("user-1", subject));

        Assert.Equal(ProviderLinkState.NeedsBinding, state);
    }

    [Fact]
    public async Task DisabledSwitchMapsToNeedsPermission()
    {
        (_, Fixture fixture, string subject) = await BindAsync();
        fixture.Handler.Respond(HttpStatusCode.Forbidden,
            """{"success":false,"code":403,"message":"allow third party fetch player is disabled"}""");

        ProviderLinkState state = await fixture.Authorizer.ProbeAsync(new("user-1", subject));

        Assert.Equal(ProviderLinkState.NeedsPermission, state);
    }

    [Fact]
    public async Task ProbeReadyOnSuccess()
    {
        (_, Fixture fixture, string subject) = await BindAsync();
        fixture.Handler.Respond(json: """{"success":true,"code":200}""");

        ProviderLinkState state = await fixture.Authorizer.ProbeAsync(new("user-1", subject));

        Assert.Equal(ProviderLinkState.Ready, state);
    }
}
