using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Auth;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class DivingFishAuthorizerTests
{
    private const string DiscoveryJson = """
        {
          "issuer": "https://auth.diving-fish.com",
          "token_endpoint": "https://auth.diving-fish.com/oauth/token",
          "device_authorization_endpoint": "https://auth.diving-fish.com/oauth/device_authorization",
          "revocation_endpoint": "https://auth.diving-fish.com/oauth/revoke",
          "jwks_uri": "https://auth.diving-fish.com/.well-known/jwks.json"
        }
        """;

    private const string DeviceJson = """
        {
          "device_code": "device-code",
          "user_code": "BCDF-GHJK",
          "verification_uri": "https://auth.diving-fish.com/device",
          "verification_uri_complete": "https://auth.diving-fish.com/device?user_code=BCDF-GHJK",
          "expires_in": 600,
          "interval": 5
        }
        """;

    private const string TokenJson = """
        {"access_token":"access-token","expires_in":300,"scope":"prober.records.read"}
        """;

    private static DivingFishAuthorizer CreateAuthorizer(RecordingHandler handler, out string clientId)
    {
        clientId = "lemonkuma";
        DfOAuthClient oauth = new(new DfOAuthOptions
        {
            ClientId = clientId,
            ClientSecret = "secret",
            BaseAddress = new("https://auth.diving-fish.com/"),
        }, handler);
        return new(oauth, clientId);
    }

    private static string Form(string? body) => Uri.UnescapeDataString(body ?? "").Replace('+', ' ');

    [Fact]
    public void SubjectIsLowercaseSha256OfClientAndUser()
    {
        DivingFishAuthorizer authorizer = CreateAuthorizer(new RecordingHandler(), out string clientId);
        string expected = "ref:" + Convert.ToHexStringLower(
            SHA256.HashData(Encoding.UTF8.GetBytes($"{clientId}:user-1")));

        Assert.Equal(expected, authorizer.CreateSubject("user-1"));
        Assert.Matches("^ref:[0-9a-f]{64}$", authorizer.CreateSubject("user-1"));
    }

    [Fact]
    public async Task BeginBindingSendsSubjectRefAndLabel()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: DeviceJson);
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);

        BindingStart start = await authorizer.BeginBindingAsync("user-1", "QQ 11****14");

        (string path, string form) = (handler.Requests[1].Path, Form(handler.Requests[1].Body));
        Assert.Equal("/oauth/device_authorization", path);
        Assert.Contains($"subject_ref=ref:{authorizer.CreateSubject("user-1")[4..]}", form);
        Assert.Contains("binding_label=QQ 11****14", form);
        Assert.NotNull(start.Subject);
        Assert.Equal("BCDF-GHJK", start.UserCode);
    }

    [Fact]
    public async Task DeviceTokenIsCachedAndReused()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: DeviceJson);
        handler.Respond(json: TokenJson);
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);

        BindingStart start = await authorizer.BeginBindingAsync("user-1", "label");
        Assert.Equal(ProviderBindingState.Completed, await authorizer.PollBindingAsync(start));

        ProviderLink link = new("user-1", start.Subject!);
        ProviderToken first = await authorizer.GetAccessTokenAsync(link);
        ProviderToken second = await authorizer.GetAccessTokenAsync(link);

        Assert.Equal("access-token", first.AccessToken);
        Assert.Same(first, second);
        Assert.Single(handler.Requests.Where(r => r.Path == "/oauth/token"));
    }

    [Fact]
    public async Task PendingPollStaysPending()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: DeviceJson);
        handler.Respond(HttpStatusCode.BadRequest, """{"error":"authorization_pending"}""");
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);

        BindingStart start = await authorizer.BeginBindingAsync("user-1", "label");

        Assert.Equal(ProviderBindingState.Pending, await authorizer.PollBindingAsync(start));
    }

    [Fact]
    public async Task SlowDownPollStaysPendingAndDeniedEndsBinding()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: DeviceJson);
        handler.Respond(HttpStatusCode.TooManyRequests, """{"error":"slow_down"}""");
        handler.Respond(HttpStatusCode.BadRequest, """{"error":"access_denied"}""");
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);
        BindingStart start = await authorizer.BeginBindingAsync("user-1", "label");

        Assert.Equal(ProviderBindingState.Pending, await authorizer.PollBindingAsync(start));
        Assert.Equal(ProviderBindingState.Denied, await authorizer.PollBindingAsync(start));
    }

    [Fact]
    public async Task ConsentRequiredIsNeedsBindingAndThrowsFromGetToken()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(HttpStatusCode.BadRequest,
            """{"error":"consent_required","error_description":"user has not consented"}""");
        handler.Respond(HttpStatusCode.BadRequest,
            """{"error":"consent_required","error_description":"scope not granted"}""");
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);
        ProviderLink link = new("user-1", authorizer.CreateSubject("user-1"));

        Assert.Equal(ProviderLinkState.NeedsBinding, await authorizer.ProbeAsync(link));
        DfOAuthException exception = await Assert.ThrowsAsync<DfOAuthException>(
            () => authorizer.GetAccessTokenAsync(link));
        Assert.Equal(DfOAuthError.ConsentRequired, exception.Kind);
    }

    [Fact]
    public async Task ExchangeSendsOnBehalfOfGrant()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: TokenJson);
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out string clientId);
        ProviderLink link = new("user-1", authorizer.CreateSubject("user-1"));

        await authorizer.GetAccessTokenAsync(link);

        string form = Form(handler.Requests[1].Body);
        Assert.Equal("/oauth/token", handler.Requests[1].Path);
        Assert.Contains("grant_type=urn:diving-fish:params:oauth:grant-type:on-behalf-of", form);
        Assert.Contains("client_id=" + clientId, form);
        Assert.Contains("subject=ref:", form);
        Assert.Contains("scope=prober.records.read", form);
    }

    [Fact]
    public async Task RevokeRemovesCacheAndPostsToken()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        handler.Respond(json: TokenJson);
        handler.Respond(json: "{}");
        DivingFishAuthorizer authorizer = CreateAuthorizer(handler, out _);
        ProviderLink link = new("user-1", authorizer.CreateSubject("user-1"));
        await authorizer.GetAccessTokenAsync(link);

        await authorizer.RevokeAsync(link);

        RecordedRequest revoke = handler.Requests[^1];
        Assert.Equal("/oauth/revoke", revoke.Path);
        Assert.Contains("token=access-token", Form(revoke.Body));
        Assert.Equal(ProviderLinkState.NeedsBinding, await ProbeAfterRevoke(handler, authorizer, link));
    }

    private static async Task<ProviderLinkState> ProbeAfterRevoke(RecordingHandler handler,
        DivingFishAuthorizer authorizer, ProviderLink link)
    {
        handler.Respond(HttpStatusCode.BadRequest, """{"error":"consent_required"}""");
        return await authorizer.ProbeAsync(link);
    }

    [Fact]
    public async Task DiscoveryIsCached()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson);
        DfOAuthClient oauth = new(new DfOAuthOptions { ClientId = "c", ClientSecret = "s" }, handler);

        await oauth.GetMetadataAsync();
        await oauth.GetMetadataAsync();

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ForeignIssuerIsRejected()
    {
        RecordingHandler handler = new();
        handler.Respond(json: DiscoveryJson.Replace("auth.diving-fish.com", "evil.example"));
        DfOAuthClient oauth = new(new DfOAuthOptions { ClientId = "c", ClientSecret = "s" }, handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() => oauth.GetMetadataAsync());
    }
}
