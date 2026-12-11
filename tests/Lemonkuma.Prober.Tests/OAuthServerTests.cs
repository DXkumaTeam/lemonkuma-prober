using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan delta) => _now += delta;
}

public class OAuthFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "http://localhost";

    public MutableTimeProvider Clock { get; } = new();

    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OAuth:Issuer"] = Issuer,
                ["OAuth:AdminUsers:0"] = "console-admin",
                ["ConnectionStrings:Postgres"] = "Host=unused",
            }));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<ProberDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.RemoveAll<ProberDbContext>();
            services.RemoveAll(typeof(IDbContextOptionsConfiguration<ProberDbContext>));
            _connection.Open();
            services.AddDbContext<ProberDbContext>(options => options.UseSqlite(_connection));
            services.AddSingleton<TimeProvider>(Clock);
            services.AddDataProtection().UseEphemeralDataProtectionProvider();
        });
    }

    public HttpClient NewClient() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(Issuer),
    });

    public void ResetDatabase()
    {
        _ = CreateClient();
        using IServiceScope scope = Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<ProberDbContext>().Database.EnsureCreated();
    }
}

public sealed class OAuthServerTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    private static string Challenge(string verifier) =>
        Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    private static string NewVerifier() => Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(48));

    private async Task<(App App, string Secret)> CreateAppAsync(HttpClient client, DeploymentKind kind,
        ReviewState review, params Scope[] scopes)
    {
        App app = new()
        {
            ClientId = "c-" + Guid.NewGuid().ToString("N"),
            ClientSecretHash = "",
            DeploymentKind = kind,
            ReviewState = review,
            Name = "测试应用",
            Description = "描述<script>",
        };
        app.RedirectUris.Add(new AppRedirectUri { Uri = "https://app.example/callback" });
        foreach (Scope scope in scopes)
        {
            app.Scopes.Add(new AppScope { Scope = scope });
        }

        string secret = "";
        if (kind == DeploymentKind.Confidential)
        {
            secret = "s-" + Guid.NewGuid().ToString("N");
            app.ClientSecretHash = TokenHasher.Hash(secret);
        }

        using IServiceScope scope_ = factory.Services.CreateScope();
        ProberDbContext context = scope_.ServiceProvider.GetRequiredService<ProberDbContext>();
        context.Apps.Add(app);
        await context.SaveChangesAsync();
        return (app, secret);
    }

    /// <summary>Seeds one authorized user for the app, optionally already revoked.</summary>
    private async Task<User> SeedAuthorizationAsync(App app, bool revoked = false)
    {
        User user = await factory.CreateUserAsync("seeded");
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        context.Authorizations.Add(new PersistenceAuthorization
        {
            UserId = user.Id,
            AppId = app.Id,
            RevokedAt = revoked ? DateTimeOffset.UtcNow : null,
        });
        await context.SaveChangesAsync();
        return user;
    }

    private static void AsUser(HttpClient client, User user)
    {
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
    }

    private async Task<HttpResponseMessage> AuthorizeAsync(HttpClient client, User user, App app, string verifier,
        Scope[] scopes, string state = "st", string? nonce = null, string? challenge = null)
    {
        AsUser(client, user);
        return await client.PostAsJsonAsync("/api/authorize", new
        {
            responseType = "code",
            decision = "approve",
            clientId = app.ClientId,
            redirectUri = "https://app.example/callback",
            state,
            codeChallenge = challenge ?? Challenge(verifier),
            nonce = nonce ?? "",
            scope = string.Join(' ', scopes.Select(ScopeWire.ToWire)),
            granted = scopes.Select(ScopeWire.ToWire),
        });
    }

    private static async Task<string> CodeFromAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string location = document.RootElement.GetProperty("redirect").GetString()!;
        return Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(location).Query)["code"]!;
    }

    private static async Task<string> RedirectFromAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("redirect").GetString()!;
    }

    private static async Task<Dictionary<string, JsonElement>> TokenAsync(HttpClient client, string clientId,
        string? secret, Dictionary<string, string> form)
    {
        client.DefaultRequestHeaders.Authorization = secret is null
            ? null
            : System.Net.Http.Headers.AuthenticationHeaderValue.Parse(ClientAuthenticator.Basic(clientId, secret));
        if (secret is null)
        {
            form["client_id"] = clientId;
        }

        HttpResponseMessage response = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(form));
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        Dictionary<string, JsonElement> result = document.RootElement.EnumerateObject()
            .ToDictionary(x => x.Name, x => x.Value.Clone());
        response.Headers.TryGetValues("WWW-Authenticate", out _);
        return result;
    }

    private async Task<JsonWebToken> ValidateWithJwksAsync(HttpClient client, string token)
    {
        string jwks = await client.GetStringAsync("/.well-known/jwks.json");
        JsonWebTokenHandler handler = new();
        TokenValidationResult result = await handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = OAuthFactory.Issuer,
            ValidAudience = OAuthFactory.Issuer,
            IssuerSigningKeys = new JsonWebKeySet(jwks).GetSigningKeys(),
            ValidateLifetime = true,
        });

        Assert.True(result.IsValid, result.Exception?.Message);
        return (JsonWebToken)result.SecurityToken;
    }

    [Fact]
    public async Task DiscoveryAdvertisesPkceAndAllGrants()
    {
        HttpClient client = factory.NewClient();
        string json = await client.GetStringAsync("/.well-known/oauth-authorization-server");
        using JsonDocument document = JsonDocument.Parse(json);

        JsonElement methods = document.RootElement.GetProperty("code_challenge_methods_supported");
        Assert.Equal("S256", methods[0].GetString());
        Assert.Contains("on-behalf-of", document.RootElement.GetProperty("grant_types_supported").ToString());
        Assert.Equal(OAuthFactory.Issuer, document.RootElement.GetProperty("issuer").GetString());
        Assert.Equal(OAuthFactory.Issuer + "/authorize",
            document.RootElement.GetProperty("authorization_endpoint").GetString());
    }

    [Fact]
    public async Task AuthorizationCodeFlowIssuesTokenThatVerifiesAndCarriesClaims()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead, Scope.RecordsRead);
        User user = await factory.CreateUserAsync("alice");
        string verifier = NewVerifier();

        HttpResponseMessage consent = await AuthorizeAsync(client, user, app, verifier,
            [Scope.ProfileRead, Scope.RecordsRead], nonce: "nonce-1");
        string code = await CodeFromAsync(consent);

        Dictionary<string, JsonElement> token = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        });

        Assert.False(token.ContainsKey("error"));
        string access = token["access_token"].GetString()!;
        JsonWebToken jwt = await ValidateWithJwksAsync(client, access);
        Assert.Equal(user.Id.ToString(), jwt.Subject);
        Assert.Equal("nonce-1", jwt.GetClaim("nonce").Value);
        Assert.Contains("records.read", jwt.GetClaim("scope").Value);
        Assert.Equal(OAuthFactory.Issuer, jwt.Audiences.Single());

        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", access);
        JsonElement info = await client.GetFromJsonAsync<JsonElement>("/oauth/userinfo");
        Assert.Equal(user.Id, info.GetProperty("sub").GetGuid());
    }

    [Fact]
    public async Task MissingStateOrChallengeRedirectsWithInvalidRequest()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Approved, Scope.ProfileRead);
        User user = await factory.CreateUserAsync("bob");
        AsUser(client, user);

        object Body(string state, string challenge) => new
        {
            responseType = "code",
            decision = "approve",
            clientId = app.ClientId,
            redirectUri = "https://app.example/callback",
            state,
            codeChallenge = challenge,
            scope = ScopeWire.ProfileRead,
            granted = new[] { ScopeWire.ProfileRead },
        };

        static async Task<string> RedirectOfAsync(HttpResponseMessage response)
        {
            using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return document.RootElement.GetProperty("redirect").GetString()!;
        }

        HttpResponseMessage noState = await client.PostAsJsonAsync("/api/authorize",
            Body("", Challenge(NewVerifier())));
        Assert.Contains("error=invalid_request", await RedirectOfAsync(noState));

        HttpResponseMessage noChallenge = await client.PostAsJsonAsync("/api/authorize", Body("st", ""));
        string location = await RedirectOfAsync(noChallenge);
        Assert.Contains("error=invalid_request", location);
        Assert.Contains("state=st", location);
    }

    [Fact]
    public async Task WrongVerifierIsRejected()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("carol");

        string code = await CodeFromAsync(await AuthorizeAsync(client, user, app, NewVerifier(), [Scope.ProfileRead]));
        Dictionary<string, JsonElement> token = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = NewVerifier(),
        });

        Assert.Equal("invalid_grant", token["error"].GetString());
    }

    [Fact]
    public async Task ReplayingCodeRevokesIssuedTokens()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("dave");
        string verifier = NewVerifier();
        string code = await CodeFromAsync(await AuthorizeAsync(client, user, app, verifier, [Scope.ProfileRead]));

        Dictionary<string, string> redemption = new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        };
        Dictionary<string, JsonElement> first = await TokenAsync(client, app.ClientId, secret, new(redemption));
        Assert.False(first.ContainsKey("error"));

        Dictionary<string, JsonElement> replay = await TokenAsync(client, app.ClientId, secret, new(redemption));
        Assert.Equal("invalid_grant", replay["error"].GetString());

        client.DefaultRequestHeaders.Authorization = new("Bearer", first["access_token"].GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/oauth/userinfo")).StatusCode);

        Dictionary<string, JsonElement> refresh = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = first["refresh_token"].GetString()!,
        });
        Assert.Equal("invalid_grant", refresh["error"].GetString());
    }

    [Fact]
    public async Task RefreshRotationInvalidatesTheOldToken()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("erin");
        string verifier = NewVerifier();
        string code = await CodeFromAsync(await AuthorizeAsync(client, user, app, verifier, [Scope.ProfileRead]));
        Dictionary<string, JsonElement> first = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        });
        string oldRefresh = first["refresh_token"].GetString()!;

        Dictionary<string, JsonElement> rotated = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = oldRefresh,
        });
        Assert.False(rotated.ContainsKey("error"));
        Assert.NotEqual(oldRefresh, rotated["refresh_token"].GetString());

        Dictionary<string, JsonElement> reused = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = oldRefresh,
        });
        Assert.Equal("invalid_grant", reused["error"].GetString());
    }

    [Fact]
    public async Task DeviceFlowPendingSlowDownApproveAndIssue()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("frank");

        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        string subjectRef = "ref:" + UserDirectory.RefFor(app.ClientId, "qq-123");
        string storedRef = subjectRef[4..];
        HttpResponseMessage start = await client.PostAsync("/oauth/device_authorization", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["scope"] = ScopeWire.ProfileRead,
                ["binding_label"] = "QQ 123",
                ["subject_ref"] = subjectRef,
            }));
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        string deviceCode = document.RootElement.GetProperty("device_code").GetString()!;
        string userCode = document.RootElement.GetProperty("user_code").GetString()!;
        Assert.Equal(OAuthFactory.Issuer + "/device",
            document.RootElement.GetProperty("verification_uri").GetString());

        Dictionary<string, JsonElement> pending = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.DeviceCodeGrant,
            ["device_code"] = deviceCode,
        });
        Assert.Equal("authorization_pending", pending["error"].GetString());

        Dictionary<string, JsonElement> fast = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.DeviceCodeGrant,
            ["device_code"] = deviceCode,
        });
        Assert.Equal("slow_down", fast["error"].GetString());

        AsUser(client, user);
        HttpResponseMessage approve = await client.PostAsJsonAsync("/api/device", new
        {
            userCode,
            decision = "approve",
            granted = new[] { ScopeWire.ProfileRead },
        });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        factory.Clock.Advance(TimeSpan.FromSeconds(20));
        Dictionary<string, JsonElement> issued = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.DeviceCodeGrant,
            ["device_code"] = deviceCode,
        });
        Assert.False(issued.ContainsKey("error"));
        JsonWebToken jwt = await ValidateWithJwksAsync(client, issued["access_token"].GetString()!);
        Assert.Equal(user.Id.ToString(), jwt.Subject);

        // The supplied ref is the one stored and reusable by on-behalf-of.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            Assert.Equal(storedRef,
                (await context.DeviceCodes.SingleAsync(x => x.UserCode == userCode)).SubjectRef);
            Assert.True(await context.Authorizations.AnyAsync(x =>
                x.AppId == app.Id && x.UserId == user.Id && x.SubjectRef == storedRef));
        }

        Dictionary<string, JsonElement> onBehalf = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = subjectRef,
        });
        Assert.False(onBehalf.ContainsKey("error"));
        JsonWebToken behalf = await ValidateWithJwksAsync(client, onBehalf["access_token"].GetString()!);
        Assert.Equal(user.Id.ToString(), behalf.Subject);
    }

    [Fact]
    public async Task DeviceAuthorizationRejectsMalformedSubjectRef()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));

        foreach (string bad in new[] { "nope", "ref:", "ref:" + new string('A', 64),
                     "ref:" + new string('a', 63), "ref:" + new string('a', 65) })
        {
            HttpResponseMessage response = await client.PostAsync("/oauth/device_authorization",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["scope"] = ScopeWire.ProfileRead,
                    ["subject_ref"] = bad,
                }));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(OAuthError.InvalidRequest, await response.Content.ReadAsStringAsync());
        }

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.False(await context.DeviceCodes.AnyAsync(x => x.AppId == app.Id));
    }

    [Fact]
    public async Task OnBehalfOfNeedsConfidentialClientAndConsent()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App secretApp, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential,
            ReviewState.Approved, Scope.ProfileRead);
        (App publicApp, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("grace");

        Dictionary<string, JsonElement> publicAttempt = await TokenAsync(client, publicApp.ClientId, null, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = "sub:" + user.Id,
        });
        Assert.Equal("unauthorized_client", publicAttempt["error"].GetString());

        Dictionary<string, JsonElement> unknown = await TokenAsync(client, secretApp.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = "ref:" + new string('a', 64),
        });
        Assert.Equal("consent_required", unknown["error"].GetString());

        string verifier = NewVerifier();
        string code = await CodeFromAsync(await AuthorizeAsync(client, user, secretApp, verifier, [Scope.ProfileRead]));
        await TokenAsync(client, secretApp.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        });

        Dictionary<string, JsonElement> issued = await TokenAsync(client, secretApp.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = "sub:" + user.Id,
        });
        Assert.False(issued.ContainsKey("error"));
        Assert.Equal(300, issued["expires_in"].GetInt32());
    }

    [Fact]
    public async Task ClientKindMismatchesAreRejected()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App publicApp, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Approved,
            Scope.ProfileRead);
        (App secretApp, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential,
            ReviewState.Approved, Scope.ProfileRead);

        Dictionary<string, JsonElement> publicWithSecret = await TokenAsync(client, publicApp.ClientId, "nope",
            new() { ["grant_type"] = "refresh_token", ["refresh_token"] = "x" });
        Assert.Equal("invalid_client", publicWithSecret["error"].GetString());

        Dictionary<string, JsonElement> missingSecret = await TokenAsync(client, secretApp.ClientId, null,
            new() { ["grant_type"] = "refresh_token", ["refresh_token"] = "x" });
        Assert.Equal("invalid_client", missingSecret["error"].GetString());

        Dictionary<string, JsonElement> wrongSecret = await TokenAsync(client, secretApp.ClientId, "wrong",
            new() { ["grant_type"] = "refresh_token", ["refresh_token"] = "x" });
        Assert.Equal("invalid_client", wrongSecret["error"].GetString());
    }

    [Fact]
    public async Task WriteScopeIsStrippedUntilTheAppIsApproved()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Pending,
            Scope.RecordsRead, Scope.RecordsWrite);
        User user = await factory.CreateUserAsync("heidi");
        string verifier = NewVerifier();

        string code = await CodeFromAsync(await AuthorizeAsync(client, user, app, verifier,
            [Scope.RecordsRead, Scope.RecordsWrite]));
        Dictionary<string, JsonElement> token = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        });
        Assert.Equal(ScopeWire.RecordsRead, token["scope"].GetString());

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            (await context.Apps.SingleAsync(x => x.Id == app.Id)).ReviewState = ReviewState.Approved;
            await context.SaveChangesAsync();
        }

        string verifier2 = NewVerifier();
        HttpResponseMessage second = await AuthorizeAsync(client, user, app, verifier2,
            [Scope.RecordsRead, Scope.RecordsWrite]);
        if (second.StatusCode != HttpStatusCode.OK)
        {
            string failureBody = (await second.Content.ReadAsStringAsync()).Replace('\n', ' ');
            Assert.Fail(second.StatusCode + " " + failureBody[..Math.Min(800, failureBody.Length)]);
        }

        string code2 = await CodeFromAsync(second);
        Dictionary<string, JsonElement> approved = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code2,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier2,
            ["scope"] = ScopeWire.RecordsRead + " " + ScopeWire.RecordsWrite,
        });
        Assert.Equal("records.read records.write", approved["scope"].GetString());
    }

    [Fact]
    public async Task RevokingRefreshTokenKillsTheGrant()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("ivan");
        string verifier = NewVerifier();
        string code = await CodeFromAsync(await AuthorizeAsync(client, user, app, verifier, [Scope.ProfileRead]));
        Dictionary<string, JsonElement> token = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = "https://app.example/callback",
            ["code_verifier"] = verifier,
        });
        string refresh = token["refresh_token"].GetString()!;

        client.DefaultRequestHeaders.Authorization = new("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        HttpResponseMessage revoked = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["token"] = refresh, ["token_type_hint"] = "refresh_token" }));
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        Dictionary<string, JsonElement> refreshAttempt = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refresh,
        });
        Assert.Equal("invalid_grant", refreshAttempt["error"].GetString());

        // Revoking the refresh also bumps the authorization version, so the access token dies now.
        client.DefaultRequestHeaders.Authorization = new("Bearer", token["access_token"].GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/oauth/userinfo")).StatusCode);
    }

    [Fact]
    public async Task DenyAndAnEmptyChoiceLandOnTheRedirect()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Approved,
            Scope.ProfileRead, Scope.RecordsRead);
        User user = await factory.CreateUserAsync("deny");
        AsUser(client, user);

        object Body(string decision, string[] granted) => new
        {
            responseType = "code",
            decision,
            clientId = app.ClientId,
            redirectUri = "https://app.example/callback",
            state = "st",
            codeChallenge = Challenge(NewVerifier()),
            scope = ScopeWire.ProfileRead + " " + ScopeWire.RecordsRead,
            granted,
        };

        string denied = await RedirectFromAsync(
            await client.PostAsJsonAsync("/api/authorize", Body("deny", [])));
        Assert.Contains("error=access_denied", denied);
        Assert.Contains("state=st", denied);

        string empty = await RedirectFromAsync(
            await client.PostAsJsonAsync("/api/authorize", Body("approve", [])));
        Assert.Contains("error=invalid_scope", empty);
    }

    [Fact]
    public async Task ConsentPageShowsTheAppAndRejectsUnregisteredRedirect()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Approved, Scope.ProfileRead);
        User user = await factory.CreateUserAsync("judy");
        AsUser(client, user);

        string query = $"?response_type=code&client_id={app.ClientId}&redirect_uri=" +
            Uri.EscapeDataString("https://app.example/callback") +
            $"&state=st&code_challenge={Challenge(NewVerifier())}&scope={ScopeWire.ProfileRead}";
        HttpResponseMessage page = await client.GetAsync("/api/authorize" + query);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        string body = await page.Content.ReadAsStringAsync();
        Assert.Contains("测试应用", body);
        Assert.Contains("描述<script>", body);

        HttpResponseMessage badRedirect = await client.GetAsync(
            $"/api/authorize?response_type=code&client_id={app.ClientId}&redirect_uri=https%3A%2F%2Fevil.example");
        Assert.Equal(HttpStatusCode.BadRequest, badRedirect.StatusCode);
        Assert.Contains("invalid_request", await badRedirect.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnreviewedAppStopsAtFiftyAuthorizedUsersAndResumesOnApprovalOrRevocation()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Pending, Scope.ProfileRead);
        for (int i = 0; i < 49; i++)
        {
            await SeedAuthorizationAsync(app);
        }

        User fiftieth = await factory.CreateUserAsync("fiftieth");
        HttpResponseMessage allowed = await AuthorizeAsync(client, fiftieth, app, NewVerifier(), [Scope.ProfileRead]);
        Assert.True(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(
            await RedirectFromAsync(allowed)).Query).ContainsKey("code"));

        User fiftyFirst = await factory.CreateUserAsync("fifty-first");
        HttpResponseMessage refused = await AuthorizeAsync(client, fiftyFirst, app, NewVerifier(), [Scope.ProfileRead]);
        Uri location = new(await RedirectFromAsync(refused));
        Dictionary<string, Microsoft.Extensions.Primitives.StringValues> error =
            Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        Assert.Equal(OAuthError.AccessDenied, error["error"].ToString());
        Assert.Contains("50 authorized users", error["error_description"].ToString());

        // Revoked rows do not count; still 50 live, so the refusal stands.
        await SeedAuthorizationAsync(app, revoked: true);
        HttpResponseMessage stillRefused = await AuthorizeAsync(client, fiftyFirst, app, NewVerifier(),
            [Scope.ProfileRead]);
        Assert.Equal(OAuthError.AccessDenied, Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(await RedirectFromAsync(stillRefused)).Query)["error"].ToString());

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            PersistenceAuthorization live = await context.Authorizations
                .FirstAsync(x => x.AppId == app.Id && x.RevokedAt == null);
            live.RevokedAt = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
        }

        HttpResponseMessage afterRevoke = await AuthorizeAsync(client, fiftyFirst, app, NewVerifier(),
            [Scope.ProfileRead]);
        Assert.True(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(await RedirectFromAsync(afterRevoke)).Query).ContainsKey("code"));

        // Review lifts the cap entirely.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            App row = await context.Apps.SingleAsync(x => x.Id == app.Id);
            row.ReviewState = ReviewState.Approved;
            await context.SaveChangesAsync();
        }

        User fiftySecond = await factory.CreateUserAsync("fifty-second");
        HttpResponseMessage approvedApp = await AuthorizeAsync(client, fiftySecond, app, NewVerifier(),
            [Scope.ProfileRead]);
        Assert.True(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(await RedirectFromAsync(approvedApp)).Query).ContainsKey("code"));
    }

    [Fact]
    public async Task ReconsentOfARevokedRowRechecksTheCap()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, _) = await CreateAppAsync(client, DeploymentKind.Public, ReviewState.Pending, Scope.ProfileRead);
        for (int i = 0; i < 50; i++)
        {
            await SeedAuthorizationAsync(app);
        }

        User returning = await SeedAuthorizationAsync(app, revoked: true);

        HttpResponseMessage refused = await AuthorizeAsync(client, returning, app, NewVerifier(),
            [Scope.ProfileRead]);
        Assert.Equal(OAuthError.AccessDenied, Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(await RedirectFromAsync(refused)).Query)["error"].ToString());

        // Freeing one live slot lets the revoked row come back.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            PersistenceAuthorization live = await context.Authorizations
                .FirstAsync(x => x.AppId == app.Id && x.RevokedAt == null);
            live.RevokedAt = DateTimeOffset.UtcNow;
            await context.SaveChangesAsync();
        }

        HttpResponseMessage allowed = await AuthorizeAsync(client, returning, app, NewVerifier(),
            [Scope.ProfileRead]);
        Assert.True(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(await RedirectFromAsync(allowed)).Query).ContainsKey("code"));
    }

    [Fact]
    public async Task DeviceApprovalShowsTheCapAndPollingSaysAccessDenied()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Pending,
            Scope.ProfileRead);
        for (int i = 0; i < 50; i++)
        {
            await SeedAuthorizationAsync(app);
        }

        async Task<(string DeviceCode, string UserCode)> StartAsync()
        {
            HttpResponseMessage start = await client.PostAsync("/oauth/device_authorization",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = app.ClientId,
                    ["client_secret"] = secret,
                    ["scope"] = ScopeWire.ProfileRead,
                }));
            using JsonDocument started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
            return (started.RootElement.GetProperty("device_code").GetString()!,
                started.RootElement.GetProperty("user_code").GetString()!);
        }

        (string firstCode, string firstUserCode) = await StartAsync();

        User user = await factory.CreateUserAsync("blocked");
        AsUser(client, user);

        HttpResponseMessage refused = await client.PostAsJsonAsync("/api/device", new
        {
            userCode = firstUserCode,
            decision = "approve",
            granted = new[] { ScopeWire.ProfileRead },
        });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("50 authorized users", await refused.Content.ReadAsStringAsync());

        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        Dictionary<string, JsonElement> denied = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.DeviceCodeGrant,
            ["device_code"] = firstCode,
        });
        Assert.Equal(OAuthError.AccessDenied, denied["error"].GetString());

        // A refused approval is final for its code; a retry starts a new one after review.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            App row = await context.Apps.SingleAsync(x => x.Id == app.Id);
            row.ReviewState = ReviewState.Approved;
            await context.SaveChangesAsync();
        }

        (string secondCode, string secondUserCode) = await StartAsync();
        HttpResponseMessage allowed = await client.PostAsJsonAsync("/api/device", new
        {
            userCode = secondUserCode,
            decision = "approve",
            granted = new[] { ScopeWire.ProfileRead },
        });
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        Assert.False(string.IsNullOrEmpty(secondCode));
    }

    private async Task<(App App, string Secret, User User, string SubjectRef)> BindByDeviceAsync(HttpClient client,
        string externalId)
    {
        (App app, string secret) = await CreateAppAsync(client, DeploymentKind.Confidential, ReviewState.Approved,
            Scope.ProfileRead);
        User user = await factory.CreateUserAsync("bound");
        string subjectRef = "ref:" + UserDirectory.RefFor(app.ClientId, externalId);

        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        HttpResponseMessage start = await client.PostAsync("/oauth/device_authorization", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["client_id"] = app.ClientId,
                ["client_secret"] = secret,
                ["scope"] = ScopeWire.ProfileRead,
                ["subject_ref"] = subjectRef,
            }));
        using JsonDocument started = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
        string userCode = started.RootElement.GetProperty("user_code").GetString()!;

        AsUser(client, user);
        HttpResponseMessage approve = await client.PostAsJsonAsync("/api/device", new
        {
            userCode,
            decision = "approve",
            granted = new[] { ScopeWire.ProfileRead },
        });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        return (app, secret, user, subjectRef);
    }

    [Fact]
    public async Task OnBehalfOfAcceptsTheUrnSpellingAndTheSubjectRefKey()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret, User user, string subjectRef) = await BindByDeviceAsync(client, "ext-urn");

        Dictionary<string, JsonElement> viaUrn = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrantUrn,
            ["subject_ref"] = subjectRef,
        });
        Assert.False(viaUrn.ContainsKey("error"));
        JsonWebToken urnToken = await ValidateWithJwksAsync(client, viaUrn["access_token"].GetString()!);
        Assert.Equal(user.Id.ToString(), urnToken.Subject);

        Dictionary<string, JsonElement> viaBareName = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = subjectRef,
        });
        Assert.False(viaBareName.ContainsKey("error"));
        await ValidateWithJwksAsync(client, viaBareName["access_token"].GetString()!);
    }

    [Fact]
    public async Task RevokeBySubjectEndsTheAuthorizationAndItsTokens()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (App app, string secret, _, string subjectRef) = await BindByDeviceAsync(client, "ext-revoke");

        Dictionary<string, JsonElement> ticket = await TokenAsync(client, app.ClientId, secret, new()
        {
            ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
            ["subject"] = subjectRef,
        });
        string access = ticket["access_token"].GetString()!;

        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        HttpResponseMessage revoked = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["client_id"] = app.ClientId,
                ["client_secret"] = secret,
                ["subject"] = subjectRef,
            }));
        Assert.Equal(HttpStatusCode.OK, revoked.StatusCode);

        client.DefaultRequestHeaders.Authorization = new("Bearer", access);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/oauth/userinfo")).StatusCode);

        client.DefaultRequestHeaders.Authorization = new("Basic", Convert.ToBase64String(
            Encoding.UTF8.GetBytes($"{app.ClientId}:{secret}")));
        HttpResponseMessage form = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = TokenGrantService.OnBehalfOfGrant,
                ["subject"] = subjectRef,
            }));
        using JsonDocument body = JsonDocument.Parse(await form.Content.ReadAsStringAsync());
        Assert.Equal(OAuthError.ConsentRequired, body.RootElement.GetProperty("error").GetString());

        // Idempotent: revoking an already-revoked subject still answers 200.
        HttpResponseMessage again = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["client_id"] = app.ClientId,
                ["client_secret"] = secret,
                ["subject"] = subjectRef,
            }));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
    }
}
