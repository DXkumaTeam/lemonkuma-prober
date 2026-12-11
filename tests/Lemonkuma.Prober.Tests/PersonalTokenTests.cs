using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

/// <summary>Self-hosted shape: third-party registration closed, only personal tokens remain.</summary>
public sealed class ClosedAppsFactory : OAuthFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["OAuth:ThirdPartyAppsEnabled"] = "false" }));
    }
}

public sealed class SmallPersonalLimitFactory : OAuthFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["OAuth:PersonalTokenCallsPerMinute"] = "1" }));
    }
}

public sealed class PersonalTokenTests(ClosedAppsFactory factory) : IClassFixture<ClosedAppsFactory>
{
    private async Task<User> CreateUserAsync(HttpClient client)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "personal-user" };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private static void AsUser(HttpClient client, User user)
    {
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
    }

    private static void AsToken(HttpClient client, string token) =>
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

    private static async Task<string> IssueAsync(HttpClient client)
    {
        HttpResponseMessage response = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task TheTokenIsShownOnceAndReachesEveryScopeWithoutBillingApps()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync(client);
        AsUser(client, user);

        HttpResponseMessage created = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument document = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        string token = document.RootElement.GetProperty("token").GetString()!;
        Assert.StartsWith("lpt_", token);

        JsonElement status = await client.GetFromJsonAsync<JsonElement>("/api/personal-token");
        Assert.True(status.GetProperty("exists").GetBoolean());
        Assert.False(status.TryGetProperty("token", out _));

        AsToken(client, token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/records")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/records", null)).StatusCode);

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Empty(context.QuotaCounters);

        JsonElement info = await client.GetFromJsonAsync<JsonElement>("/oauth/userinfo");
        Assert.Equal("personal", info.GetProperty("client_id").GetString());
        Assert.Contains("records.write", info.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task RotationAndRevocationInvalidateTheOldValue()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync(client);
        AsUser(client, user);

        string old = await IssueAsync(client);
        string fresh = await IssueAsync(client);
        Assert.NotEqual(old, fresh);

        AsToken(client, old);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);

        AsToken(client, fresh);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        AsUser(client, user);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/personal-token")).StatusCode);

        AsToken(client, fresh);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task AnExpiredTokenIsRejected()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync(client);
        AsUser(client, user);
        string token = await IssueAsync(client);

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            (await context.PersonalTokens.Where(x => x.UserId == user.Id && x.RevokedAt == null).SingleAsync())
                .ExpiresAt = factory.Clock.GetUtcNow().AddSeconds(-1);
            await context.SaveChangesAsync();
        }

        AsToken(client, token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task ThirdPartyEndpointsAreClosedButPersonalTokensStillWork()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync(client);
        AsUser(client, user);
        string token = await IssueAsync(client);

        App app = new()
        {
            ClientId = "closed-app",
            ClientSecretHash = TokenHasher.Hash("secret"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "closed",
        };
        app.RedirectUris.Add(new AppRedirectUri { Uri = "https://app.example/callback" });
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Apps.Add(app);
            await context.SaveChangesAsync();
        }

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("closed-app:secret")));
        HttpResponseMessage tokenAttempt = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["refresh_token"] = "x" }));
        Assert.Equal(HttpStatusCode.Unauthorized, tokenAttempt.StatusCode);
        Assert.Contains("unauthorized_client", await tokenAttempt.Content.ReadAsStringAsync());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);
    }
}

public sealed class PersonalTokenRateLimitTests(SmallPersonalLimitFactory factory)
    : IClassFixture<SmallPersonalLimitFactory>
{
    [Fact]
    public async Task TheUserLevelLimitReturnsSlowDown()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            User user = new() { DisplayName = "limit-user" };
            context.Users.Add(user);
            await context.SaveChangesAsync();
            client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        }

        HttpResponseMessage created = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        string body = await created.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        string token = document.RootElement.GetProperty("token").GetString()!;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        HttpResponseMessage limited = await client.GetAsync("/api/me");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Contains("RATE_LIMITED", await limited.Content.ReadAsStringAsync());
    }
}
