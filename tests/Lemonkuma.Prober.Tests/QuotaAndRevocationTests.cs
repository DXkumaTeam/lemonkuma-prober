using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class QuotaAndRevocationTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    private static string Challenge(string verifier) =>
        Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(verifier)));

    private async Task<App> CreateAppAsync(params Scope[] scopes)
    {
        App app = new()
        {
            ClientId = "q-" + Guid.NewGuid().ToString("N"),
            ClientSecretHash = TokenHasher.Hash("secret"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "quota",
        };
        app.RedirectUris.Add(new AppRedirectUri { Uri = "https://app.example/callback" });
        foreach (Scope scope in scopes)
        {
            app.Scopes.Add(new AppScope { Scope = scope });
        }

        using IServiceScope serviceScope = factory.Services.CreateScope();
        ProberDbContext context = serviceScope.ServiceProvider.GetRequiredService<ProberDbContext>();
        context.Apps.Add(app);
        await context.SaveChangesAsync();
        return app;
    }

    private async Task<User> CreateUserAsync(string name)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = name };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private async Task<(string Access, string Refresh)> GetAccessTokenAsync(HttpClient client, App app, User user, Scope[] scopes)
    {
        string verifier = "v-" + Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());

        List<KeyValuePair<string, string>> form =
        [
            new("response_type", "code"),
            new("decision", "approve"),
            new("client_id", app.ClientId),
            new("redirect_uri", "https://app.example/callback"),
            new("state", "st"),
            new("code_challenge", Challenge(verifier)),
            new("scope", string.Join(' ', scopes.Select(ScopeWire.ToWire))),
        ];
        form.AddRange(scopes.Select(x => new KeyValuePair<string, string>("granted", ScopeWire.ToWire(x))));
        HttpResponseMessage consent = await client.PostAsync("/oauth/authorize", new FormUrlEncodedContent(form));
        string code = Microsoft.AspNetCore.WebUtilities.QueryHelpers
            .ParseQuery(consent.Headers.Location!.Query)["code"]!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:secret")));
        HttpResponseMessage token = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = "https://app.example/callback",
                ["code_verifier"] = verifier,
            }));
        using JsonDocument document = JsonDocument.Parse(await token.Content.ReadAsStringAsync());
        return (document.RootElement.GetProperty("access_token").GetString()!,
            document.RootElement.GetProperty("refresh_token").GetString()!);
    }

    private async Task SetCounterAsync(App app, Guid? userId, QuotaKind kind, DateTimeOffset window,
        int count, DateTimeOffset lastMinute)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        QuotaCounter? row = await context.QuotaCounters.SingleOrDefaultAsync(x => x.AppId == app.Id &&
            x.UserId == userId && x.Kind == kind && x.WindowStart == window);
        if (row is null)
        {
            context.QuotaCounters.Add(new QuotaCounter
            {
                AppId = app.Id,
                UserId = userId,
                Kind = kind,
                WindowStart = window,
                LastMinute = lastMinute,
                Count = count,
            });
        }
        else
        {
            row.LastMinute = lastMinute;
            row.Count = count;
        }
        await context.SaveChangesAsync();
    }

    private DateTimeOffset Day() => new(factory.Clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);

    private DateTimeOffset Hour()
    {
        DateTime utc = factory.Clock.GetUtcNow().UtcDateTime;
        return new(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerHour)), TimeSpan.Zero);
    }

    private static HttpClient AsBearer(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task SameMinuteCallsAreFreeAndTheDailyBoundReturns429()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("quota-user");
        (string token, _) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);
        AsBearer(client, token);

        DateTimeOffset stale = factory.Clock.GetUtcNow().AddMinutes(-5);
        await SetCounterAsync(app, user.Id, QuotaKind.DataUser, Day(), 198, stale);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        factory.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        HttpResponseMessage rejected = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.Contains("quota_exceeded", await rejected.Content.ReadAsStringAsync());

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Equal(200, context.QuotaCounters
            .Single(x => x.Kind == QuotaKind.DataUser && x.UserId == user.Id).Count);
    }

    [Fact]
    public async Task AppWideDailyLimitIsEnforced()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("app-quota-user");
        (string token, _) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);
        AsBearer(client, token);

        await SetCounterAsync(app, null, QuotaKind.DataApp, Day(), 1020, factory.Clock.GetUtcNow().AddMinutes(-5));

        HttpResponseMessage rejected = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    }

    [Fact]
    public async Task ExchangeHourlyLimitReturnsSlowDown()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("exchange-user");
        (string token, string presented) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);
        AsBearer(client, token);

        await SetCounterAsync(app, user.Id, QuotaKind.ExchangeUser, Hour(), 60,
            factory.Clock.GetUtcNow().AddHours(-2));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:secret")));
        HttpResponseMessage response = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = presented }));
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Contains("slow_down", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task RevokingARefreshTokenKillsTheAccessTokenImmediately()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("revoke-user");
        (string token, string presented) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:secret")));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/oauth/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = presented }))).StatusCode);

        AsBearer(client, token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/oauth/userinfo")).StatusCode);
    }

    [Fact]
    public async Task DeletingTheAppReclaimsItsQuotaCounters()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("reclaim-user");
        (string token, _) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);
        AsBearer(client, token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Apps.Remove(await context.Apps.SingleAsync(x => x.Id == app.Id));
            await context.SaveChangesAsync();
        }

        using IServiceScope verify = factory.Services.CreateScope();
        ProberDbContext verifyContext = verify.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Empty(verifyContext.QuotaCounters.Where(x => x.AppId == app.Id));
        Assert.Empty(verifyContext.Authorizations.Where(x => x.AppId == app.Id));
    }

    [Fact]
    public async Task MissingScopeIsForbidden()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead, Scope.RecordsRead);
        User user = await CreateUserAsync("scope-user");
        (string token, _) = await GetAccessTokenAsync(client, app, user, [Scope.RecordsRead]);
        AsBearer(client, token);

        HttpResponseMessage denied = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Contains("insufficient_scope", await denied.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await factory.NewClient().GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task UnbindMarksTheLinkRevokedEvenWhenTheProviderIsDisabled()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync("unbind-user");

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.ProviderLinks.Add(new ProviderLink
            {
                UserId = user.Id,
                Provider = ProberType.Lxns,
                Subject = "sub:x",
            });
            await context.SaveChangesAsync();
        }

        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage response = await client.DeleteAsync("/oauth/bind/lxns");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using IServiceScope verify = factory.Services.CreateScope();
        ProberDbContext verifyContext = verify.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Equal(Persistence.ProviderLinkState.Revoked,
            (await verifyContext.ProviderLinks.SingleAsync()).State);
    }

    [Fact]
    public async Task TheSettingsPageRevokesTheWholeGrant()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        App app = await CreateAppAsync(Scope.ProfileRead);
        User user = await CreateUserAsync("settings-user");
        (string _, string presented) = await GetAccessTokenAsync(client, app, user, [Scope.ProfileRead]);

        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        client.DefaultRequestHeaders.Authorization = null;
        HttpResponseMessage response = await client.PostAsync("/oauth/authorizations/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = app.ClientId }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{app.ClientId}:secret")));
        HttpResponseMessage refresh = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = presented }));
        Assert.Equal(HttpStatusCode.BadRequest, refresh.StatusCode);
        Assert.Contains("invalid_grant", await refresh.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task UnknownUserRevokeEndpointStillSucceeds()
    {
        HttpClient client = factory.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/oauth/authorizations/revoke",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["client_id"] = "x" }))).StatusCode);
    }
}
