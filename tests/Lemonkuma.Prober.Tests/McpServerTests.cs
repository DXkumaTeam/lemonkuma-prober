using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class McpServerTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    private static async Task<JsonElement> CallAsync(HttpClient client, string method, object? parameters = null,
        int id = 1)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "/mcp");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.Add("MCP-Protocol-Version", "2025-11-25");
        request.Content = new StringContent(JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params = parameters ?? new { },
        }), Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            string? data = body.Split('\n')
                .Where(x => x.StartsWith("data: ", StringComparison.Ordinal))
                .Select(x => x["data: ".Length..])
                .LastOrDefault();
            body = data ?? body;
        }

        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> CallToolAsync(HttpClient client, string name, object? arguments = null)
    {
        JsonElement initialize = await CallAsync(client, "initialize", new
        {
            protocolVersion = "2025-11-25",
            capabilities = new { },
            clientInfo = new { name = "tests", version = "1" },
        });
        Assert.True(initialize.TryGetProperty("result", out _));

        return await CallAsync(client, "tools/call", new { name, arguments = arguments ?? new { } }, id: 2);
    }

    private static string Text(JsonElement result) =>
        result.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? "";

    private async Task<User> CreateUserAsync(string name)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = name };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private async Task<string> PersonalTokenAsync(HttpClient client, User user)
    {
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage response = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent(new Dictionary<string, string>()));
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        return document.RootElement.GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task MissingTokenReturnsMcpStyleError()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        using HttpRequestMessage request = new(HttpMethod.Post, "/mcp");
        request.Headers.Accept.ParseAdd("application/json, text/event-stream");
        request.Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""",
            Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString());
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(-32001, document.RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task TheUserAlwaysComesFromTheToken()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User alice = await CreateUserAsync("mcp-alice");
        User bob = await CreateUserAsync("mcp-bob");

        string aliceToken = await PersonalTokenAsync(client, alice);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", aliceToken);
        JsonElement who = await CallToolAsync(client, "whoami");
        Assert.Contains(alice.Id.ToString(), Text(who));

        string bobToken = await PersonalTokenAsync(client, bob);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bobToken);
        JsonElement whoBob = await CallToolAsync(client, "whoami");
        Assert.Contains(bob.Id.ToString(), Text(whoBob));
        Assert.DoesNotContain(alice.Id.ToString(), Text(whoBob));
    }

    [Fact]
    public async Task ToolsAreScopedAndPersonalTokensHoldEveryScope()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync("mcp-scope");
        string token = await PersonalTokenAsync(client, user);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        JsonElement synced = await CallToolAsync(client, "trigger_sync", new { provider = "lxns" });
        Assert.False(synced.TryGetProperty("error", out _));
        Assert.Contains("queued", Text(synced));

        JsonElement imported = await CallToolAsync(client, "import_records", new { records = 3 });
        Assert.Contains("accepted", Text(imported));

        JsonElement listed = await CallToolAsync(client, "list_links");
        Assert.False(listed.TryGetProperty("error", out _));
    }

    [Fact]
    public async Task LinksComeOnlyFromTheTokensUser()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User owner = await CreateUserAsync("mcp-owner");
        User stranger = await CreateUserAsync("mcp-stranger");

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.ProviderLinks.Add(new ProviderLink
            {
                UserId = owner.Id,
                Provider = ProberType.Lxns,
                Subject = "sub:owner",
            });
            await context.SaveChangesAsync();
        }

        string ownerToken = await PersonalTokenAsync(client, owner);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", ownerToken);
        JsonElement ownerLinks = await CallToolAsync(client, "list_links");
        Assert.Contains("Lxns", Text(ownerLinks));

        string strangerToken = await PersonalTokenAsync(client, stranger);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", strangerToken);
        JsonElement strangerLinks = await CallToolAsync(client, "list_links");
        Assert.DoesNotContain("Lxns", Text(strangerLinks));

        // A write tool on the stranger still has no link of the owner.
        JsonElement strangerSync = await CallToolAsync(client, "trigger_sync", new { });
        Assert.Contains("\"queued\":[]", Text(strangerSync));
    }

    [Fact]
    public async Task MissingScopeIsReported()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        User user = await CreateUserAsync("mcp-noscope");
        string token = await PersonalTokenAsync(client, user);

        // A personal token always has all scopes; take a JWT narrowed to profile.read instead.
        (string access, _) = await OAuthTokenAsync(client, user, Scope.ProfileRead);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);

        JsonElement denied = await CallToolAsync(client, "import_records", new { records = 1 });
        string combined = denied.ToString();
        Assert.Contains("missing_scope", combined);
    }

    private async Task<(string Access, string Refresh)> OAuthTokenAsync(HttpClient client, User user,
        params Scope[] scopes)
    {
        App app = new()
        {
            ClientId = "mcp-" + Guid.NewGuid().ToString("N"),
            ClientSecretHash = TokenHasher.Hash("secret"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "mcp",
        };
        app.RedirectUris.Add(new AppRedirectUri { Uri = "https://app.example/callback" });
        foreach (Scope scope in scopes)
        {
            app.Scopes.Add(new AppScope { Scope = scope });
        }

        using (IServiceScope db = factory.Services.CreateScope())
        {
            ProberDbContext context = db.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Apps.Add(app);
            await context.SaveChangesAsync();
        }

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
            new("code_challenge", Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(
                System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(verifier)))),
            new("scope", string.Join(' ', scopes.Select(ScopeWire.ToWire))),
        ];
        form.AddRange(scopes.Select(x => new KeyValuePair<string, string>("granted", ScopeWire.ToWire(x))));
        HttpResponseMessage consent = await client.PostAsync("/oauth/authorize", new FormUrlEncodedContent(form));
        string code = Microsoft.AspNetCore.WebUtilities.QueryHelpers
            .ParseQuery(consent.Headers.Location!.Query)["code"]!;

        client.DefaultRequestHeaders.Remove("X-Kuma-User");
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
        client.DefaultRequestHeaders.Authorization = null;
        return (document.RootElement.GetProperty("access_token").GetString()!,
            document.RootElement.GetProperty("refresh_token").GetString()!);
    }
}
