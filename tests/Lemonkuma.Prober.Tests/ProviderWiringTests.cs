using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns.Auth;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using LinkRow = Lemonkuma.Prober.Persistence.ProviderLink;
using User = Lemonkuma.Prober.Persistence.User;
using IdentityLink = Lemonkuma.Prober.Authorization.ProviderLink;

namespace Lemonkuma.Prober.Tests;

/// <summary>Answers Lxns endpoints without a network and signs id_tokens with a throwaway key.</summary>
public sealed class FakeLxnsHandler : HttpMessageHandler
{
    public const string ClientId = "lxns-client";
    private readonly RSA _rsa = RSA.Create(2048);

    public string? Nonce { get; set; }

    public string Subject { get; set; } = "lxns-user";

    /// <summary>Refresh tokens handed out in order; empty means echo the presented one with -next.</summary>
    public Queue<string> Rotated { get; } = new();

    public List<string> TokenBodies { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;
        string? body = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken);
        HttpResponseMessage response = path switch
        {
            _ when path.Contains(".well-known/openid-configuration") => Json("""
                {"issuer":"https://lxns.test","authorization_endpoint":"https://lxns.test/oauth/authorize",
                 "token_endpoint":"https://lxns.test/oauth/token","jwks_uri":"https://lxns.test/.well-known/jwks.json",
                 "token_endpoint_auth_methods_supported":["client_secret_basic"],"scopes_supported":["openid"]}
                """),
            _ when path.Contains("jwks") => Json(Jwks()),
            _ when path.Contains("token") => TokenResponse(body),
            _ => Json("{}"),
        };
        return response;
    }

    private HttpResponseMessage TokenResponse(string? body)
    {
        TokenBodies.Add(body ?? "");
        bool refresh = JsonValue(body, "grant_type") == "refresh_token";
        string? presented = JsonValue(body, "refresh_token");
        string? refreshToken = !refresh
            ? "refresh-1"
            : Rotated.Count > 0
                ? Rotated.Dequeue()
                : presented + "-next";
        return Json(Token(refreshToken));
    }

    private static string? JsonValue(string? body, string key)
    {
        if (body is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty(key, out JsonElement value) ? value.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private string Token(string? refreshToken)
    {
        JsonWebTokenHandler handler = new();
        string idToken = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://lxns.test",
            Audience = ClientId,
            Subject = new ClaimsIdentity([new Claim("sub", Subject), new Claim("nonce", Nonce ?? "")]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "k1" }, "RS256"),
        });

        return JsonSerializer.Serialize(new
        {
            access_token = "lxns-access",
            expires_in = 300,
            refresh_token = refreshToken,
            id_token = idToken,
        });
    }

    private string Jwks()
    {
        RSAParameters parameters = _rsa.ExportParameters(false);
        return JsonSerializer.Serialize(new
        {
            keys = new[]
            {
                new
                {
                    kty = "RSA",
                    use = "sig",
                    alg = "RS256",
                    kid = "k1",
                    n = Base64UrlEncoder.Encode(parameters.Modulus),
                    e = Base64UrlEncoder.Encode(parameters.Exponent),
                },
            },
        });
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };
}

public sealed class ProviderWiredFactory : OAuthFactory
{
    public FakeLxnsHandler Handler { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Providers:Lxns:ClientId"] = FakeLxnsHandler.ClientId,
                ["Providers:Lxns:ClientSecret"] = "lxns-secret",
                ["Providers:Lxns:RedirectUri"] = "https://lemon.test/oauth/callback/lxns",
                ["Providers:Lxns:BaseAddress"] = "https://lxns.test/",
            }));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<LxnsOAuthClient>();
            services.AddSingleton(sp => new LxnsOAuthClient(new LxnsOAuthOptions
            {
                ClientId = FakeLxnsHandler.ClientId,
                ClientSecret = "lxns-secret",
                RedirectUri = new Uri("https://lemon.test/oauth/callback/lxns"),
                BaseAddress = new Uri("https://lxns.test/"),
            }, Handler, sp.GetRequiredService<TimeProvider>()));
        });
    }
}

public sealed class ProviderDisabledTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    [Fact]
    public async Task BindingAgainstADisabledProviderIsServiceUnavailable()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await SeedUserAsync(client);
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());

        HttpResponseMessage response = await client.PostAsync("/oauth/bind/lxns",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["binding_label"] = "QQ 1" }));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("provider_disabled", body);
    }

    [Fact]
    public async Task UnknownProviderIsNotFound()
    {
        HttpClient client = factory.NewClient();
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.PostAsync("/oauth/bind/nope", new FormUrlEncodedContent(new Dictionary<string, string>()))).StatusCode);
    }

    private async Task<User> SeedUserAsync(HttpClient client)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "provider-user" };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }
}

public sealed class ProviderWiringTests(ProviderWiredFactory factory) : IClassFixture<ProviderWiredFactory>
{
    [Fact]
    public async Task EnabledProviderResolvesAndTheCallbackStoresTheLink()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProviderAuthorizerResolver resolver = scope.ServiceProvider.GetRequiredService<ProviderAuthorizerResolver>();
            Assert.IsType<LxnsAuthorizer>(resolver.Get(ProberType.Lxns));
            Assert.True(resolver.StatusFor(ProberType.Lxns).Enabled);
            Assert.False(resolver.StatusFor(ProberType.DivingFish).Enabled);
        }

        User user = await SeedUserAsync();
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());

        HttpResponseMessage start = await client.PostAsync("/oauth/bind/lxns",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["binding_label"] = "QQ 42" }));
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        string state = body.RootElement.GetProperty("state").GetString()!;

        using (IServiceScope sessionScope = factory.Services.CreateScope())
        {
            PendingBindingStore store = sessionScope.ServiceProvider.GetRequiredService<PendingBindingStore>();
            PendingBinding pending = (await store.TakeAsync(state))!;
            Assert.NotNull(pending);
            await store.PutAsync(pending.UserId, pending.Provider, pending.Binding);
            factory.Handler.Nonce = pending.Binding.Nonce;
        }

        HttpResponseMessage callback = await client.GetAsync($"/oauth/callback/lxns?code=code-1&state={state}");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.EndsWith("/bind?status=done", callback.Headers.Location!.ToString());

        using IServiceScope verifyScope = factory.Services.CreateScope();
        ProberDbContext context = verifyScope.ServiceProvider.GetRequiredService<ProberDbContext>();
        LinkRow link = await context.ProviderLinks.SingleAsync();
        Assert.Equal(Persistence.ProviderLinkState.Active, link.State);
        Assert.Equal("sub:lxns-user", link.Subject);
        Assert.NotEqual("refresh-1", link.ProtectedRefreshToken);
        Assert.NotNull(link.RefreshExpiresAt);

        // A second call with the same state is rejected: the binding session was consumed.
        HttpResponseMessage replay = await client.GetAsync($"/oauth/callback/lxns?code=code-1&state={state}");
        Assert.Equal(HttpStatusCode.Redirect, replay.StatusCode);
        Assert.Contains("unknown_binding", replay.Headers.Location!.ToString());
    }

    [Fact]
    public async Task UnknownStateOnTheCallbackIsRejected()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        HttpResponseMessage response = await client.GetAsync("/oauth/callback/lxns?code=x&state=missing");
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("unknown_binding", response.Headers.Location!.ToString());
    }

    [Fact]
    public async Task RefreshedTokenIsPersistedAndUsedAfterARestart()
    {
        factory.ResetDatabase();
        factory.Handler.Subject = "lxns-user-rotated";
        factory.Handler.Rotated.Clear();
        factory.Handler.TokenBodies.Clear();
        User user = await SeedOAuthLinkAsync("refresh-1");
        LxnsAuthorizer authorizer = Authorizer();

        factory.Handler.Rotated.Enqueue("refresh-2");
        IdentityLink identity = await IdentityAsync(user.Id);
        Assert.Equal("refresh-1", identity.RefreshToken);

        await authorizer.GetAccessTokenAsync(identity);

        Assert.Equal("refresh-2", await StoredRefreshAsync(user.Id));
        Assert.Contains("refresh-1", factory.Handler.TokenBodies[^1]);

        // Simulate a restart: drop the cached access token and reload the identity from the row.
        authorizer.Invalidate(identity);
        identity = await IdentityAsync(user.Id);
        Assert.Equal("refresh-2", identity.RefreshToken);
        await authorizer.GetAccessTokenAsync(identity);
        Assert.Contains("refresh-2", factory.Handler.TokenBodies[^1]);
        Assert.Equal("refresh-2-next", await StoredRefreshAsync(user.Id));
    }

    [Fact]
    public async Task StaleRefreshDoesNotClobberANewerStoredToken()
    {
        factory.ResetDatabase();
        factory.Handler.Subject = "lxns-user-cas";
        User user = await SeedOAuthLinkAsync("newer");

        using IServiceScope scope = factory.Services.CreateScope();
        ProviderTokenStore store = scope.ServiceProvider.GetRequiredService<ProviderTokenStore>();

        Assert.Equal("newer", await store.SaveRefreshedAsync(user.Id, ProberType.Lxns, "older", "stale"));
        Assert.Equal("newer", await StoredRefreshAsync(user.Id));

        Assert.Equal("newest", await store.SaveRefreshedAsync(user.Id, ProberType.Lxns, "newer", "newest"));
        Assert.Equal("newest", await StoredRefreshAsync(user.Id));
    }

    [Fact]
    public async Task RacingWritersKeepTheFirstWinner()
    {
        factory.ResetDatabase();
        factory.Handler.Subject = "lxns-user-race";
        User user = await SeedOAuthLinkAsync("older");

        using IServiceScope first = factory.Services.CreateScope();
        using IServiceScope second = factory.Services.CreateScope();
        ProviderTokenStore firstStore = first.ServiceProvider.GetRequiredService<ProviderTokenStore>();
        ProviderTokenStore secondStore = second.ServiceProvider.GetRequiredService<ProviderTokenStore>();

        // Hydrate the second context before the first write so both carry the same version.
        await second.ServiceProvider.GetRequiredService<ProberDbContext>().ProviderLinks
            .SingleAsync(x => x.UserId == user.Id);

        Assert.Equal("a", await firstStore.SaveRefreshedAsync(user.Id, ProberType.Lxns, "older", "a"));
        Assert.Equal("a", await secondStore.SaveRefreshedAsync(user.Id, ProberType.Lxns, "older", "b"));
        Assert.Equal("a", await StoredRefreshAsync(user.Id));
    }

    [Fact]
    public async Task PendingBindingLivesInTheDatabaseAcrossScopes()
    {
        factory.ResetDatabase();
        BindingStart start = new(null, "https://lxns.test/oauth/authorize", "https://lxns.test/oauth/authorize",
            null, factory.Clock.GetUtcNow().AddMinutes(10), TimeSpan.Zero, "sub:pending", "state-pending", "verifier", "nonce");
        Guid userId = Guid.NewGuid();

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            await scope.ServiceProvider.GetRequiredService<PendingBindingStore>()
                .PutAsync(userId, ProberType.Lxns, start);
        }

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            PendingBindingRow row = await context.PendingBindings.SingleAsync(x => x.Key == "state-pending");
            Assert.DoesNotContain("verifier", row.Payload);
            PendingBinding? taken = await scope.ServiceProvider.GetRequiredService<PendingBindingStore>()
                .TakeAsync("state-pending");
            Assert.NotNull(taken);
            Assert.Equal("verifier", taken.Binding.CodeVerifier);
            Assert.Equal(userId, taken.UserId);
        }

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            Assert.Null(await scope.ServiceProvider.GetRequiredService<PendingBindingStore>()
                .TakeAsync("state-pending"));
        }
    }

    private LxnsAuthorizer Authorizer() =>
        Assert.IsType<LxnsAuthorizer>(factory.Services.GetRequiredService<ProviderAuthorizerResolver>()
            .Get(ProberType.Lxns));

    private async Task<IdentityLink> IdentityAsync(Guid userId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<ProviderLinkStore>()
            .GetActiveAsync(userId, ProberType.Lxns))!;
    }

    private async Task<string> StoredRefreshAsync(Guid userId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        LinkRow link = await context.ProviderLinks.SingleAsync(x => x.UserId == userId);
        Assert.NotNull(link.ProtectedRefreshToken);
        return scope.ServiceProvider.GetRequiredService<SecretProtector>().Unprotect(link.ProtectedRefreshToken);
    }

    private async Task<User> SeedOAuthLinkAsync(string refreshToken)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "rotated-user" };
        context.Users.Add(user);
        context.ProviderLinks.Add(new LinkRow
        {
            UserId = user.Id,
            Provider = ProberType.Lxns,
            Subject = "sub:" + factory.Handler.Subject,
            State = Persistence.ProviderLinkState.Active,
            CredentialKind = CredentialKind.OAuth,
            ProtectedRefreshToken = scope.ServiceProvider.GetRequiredService<SecretProtector>()
                .Protect(refreshToken),
        });
        await context.SaveChangesAsync();
        return user;
    }

    private async Task<User> SeedUserAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "wired-user" };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }
}
