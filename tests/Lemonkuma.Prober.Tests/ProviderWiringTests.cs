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

namespace Lemonkuma.Prober.Tests;

/// <summary>Answers Lxns endpoints without a network and signs id_tokens with a throwaway key.</summary>
public sealed class FakeLxnsHandler : HttpMessageHandler
{
    public const string ClientId = "lxns-client";
    private readonly RSA _rsa = RSA.Create(2048);

    public string? Nonce { get; set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string path = request.RequestUri!.AbsolutePath;
        HttpResponseMessage response = path switch
        {
            _ when path.Contains(".well-known/openid-configuration") => Json("""
                {"issuer":"https://lxns.test","authorization_endpoint":"https://lxns.test/oauth/authorize",
                 "token_endpoint":"https://lxns.test/oauth/token","jwks_uri":"https://lxns.test/.well-known/jwks.json",
                 "token_endpoint_auth_methods_supported":["client_secret_basic"],"scopes_supported":["openid"]}
                """),
            _ when path.Contains("jwks") => Json(Jwks()),
            _ when path.Contains("token") => Json(Token()),
            _ => Json("{}"),
        };
        return Task.FromResult(response);
    }

    private string Token()
    {
        JsonWebTokenHandler handler = new();
        string idToken = handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "https://lxns.test",
            Audience = ClientId,
            Subject = new ClaimsIdentity([new Claim("sub", "lxns-user"), new Claim("nonce", Nonce ?? "")]),
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_rsa) { KeyId = "k1" }, "RS256"),
        });

        return JsonSerializer.Serialize(new
        {
            access_token = "lxns-access",
            expires_in = 300,
            refresh_token = "refresh-1",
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

        BindingSessions sessions = factory.Services.GetRequiredService<BindingSessions>();
        PendingBinding pending = sessions.Take(state)!;
        Assert.NotNull(pending);
        sessions.Put(pending.UserId, pending.Provider, pending.Binding);
        factory.Handler.Nonce = pending.Binding.Nonce;

        HttpResponseMessage callback = await client.GetAsync($"/oauth/callback/lxns?code=code-1&state={state}");
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);

        using IServiceScope verifyScope = factory.Services.CreateScope();
        ProberDbContext context = verifyScope.ServiceProvider.GetRequiredService<ProberDbContext>();
        LinkRow link = await context.ProviderLinks.SingleAsync();
        Assert.Equal(Persistence.ProviderLinkState.Active, link.State);
        Assert.Equal("sub:lxns-user", link.Subject);
        Assert.NotEqual("refresh-1", link.ProtectedRefreshToken);
        Assert.NotNull(link.RefreshExpiresAt);

        // A second call with the same state is rejected: the binding session was consumed.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.GetAsync($"/oauth/callback/lxns?code=code-1&state={state}")).StatusCode);
    }

    [Fact]
    public async Task UnknownStateOnTheCallbackIsRejected()
    {
        HttpClient client = factory.NewClient();
        HttpResponseMessage response = await client.GetAsync("/oauth/callback/lxns?code=x&state=missing");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("unknown_binding", await response.Content.ReadAsStringAsync());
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
