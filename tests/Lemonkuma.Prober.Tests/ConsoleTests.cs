using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed partial class ConsoleTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    [GeneratedRegex("lk_[A-Za-z0-9_-]+")]
    private static partial Regex ClientIdPattern();

    [GeneratedRegex("id=\"client-secret\">([^<]+)<")]
    private static partial Regex SecretPattern();

    private async Task<User> CreateUserAsync(string name)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = name };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private static void AsUser(HttpClient client, User user)
    {
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
    }

    private async Task<(HttpResponseMessage Response, string Html)> CreateAppAsync(HttpClient client,
        string name, string kind, params string[] scopes)
    {
        List<KeyValuePair<string, string>> pairs =
        [
            new("name", name),
            new("description", "控制台描述"),
            new("homepage", ""),
            new("deployment_kind", kind),
            new("redirect_uris", "https://app.example/callback"),
        ];
        pairs.AddRange(scopes.Select(x => new KeyValuePair<string, string>("scope", x)));

        HttpResponseMessage response = await client.PostAsync("/console/apps",
            new FormUrlEncodedContent(pairs));
        return (response, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> AuthorizeAsync(HttpClient client, string clientId,
        string scope)
    {
        string verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string url = "/oauth/authorize?response_type=code&state=st&client_id=" + Uri.EscapeDataString(clientId) +
            "&redirect_uri=" + Uri.EscapeDataString("https://app.example/callback") +
            "&code_challenge=" + challenge + "&scope=" + Uri.EscapeDataString(scope);
        return await client.GetAsync(url);
    }

    [Fact]
    public async Task ConsoleNeedsLogin()
    {
        factory.ResetDatabase();
        HttpResponseMessage response = await factory.NewClient().GetAsync("/console");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string AppId(string html) =>
        Regex.Match(html, "/console/apps/([0-9a-f-]+)/").Groups[1].Value;

    [Fact]
    public async Task CreationShowsTheSecretOnceAndTheConsentPageShowsTheApp()
    {
        factory.ResetDatabase();
        User owner = await CreateUserAsync("console-owner");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        (HttpResponseMessage response, string html) = await CreateAppAsync(client, "只读应用", "Confidential",
            ScopeWire.ProfileRead);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string clientId = ClientIdPattern().Match(html).Value;
        string secret = SecretPattern().Match(html).Groups[1].Value;
        Assert.NotEmpty(clientId);
        Assert.NotEmpty(secret);

        HttpResponseMessage edit = await client.GetAsync($"/console/apps/{AppId(html)}");
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.DoesNotContain("id=\"client-secret\"", await edit.Content.ReadAsStringAsync());

        HttpResponseMessage consent = await AuthorizeAsync(client, clientId, ScopeWire.ProfileRead);
        string body = await consent.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        Assert.Contains("只读应用", body);
        Assert.Contains("控制台描述", body);
        Assert.Contains(clientId, body);

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        App app = await context.Apps.SingleAsync(x => x.ClientId == clientId);
        Assert.Equal(ReviewState.Approved, app.ReviewState);
        Assert.NotEqual(secret, app.ClientSecretHash);
        Assert.Equal(TokenHasher.Hash(secret), app.ClientSecretHash);
    }

    [Fact]
    public async Task WriteScopesWaitForReviewAndThenGrant()
    {
        factory.ResetDatabase();
        User owner = await CreateUserAsync("console-writer");
        User admin = await CreateUserAsync("console-admin");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        (_, string html) = await CreateAppAsync(client, "写应用", "Confidential",
            ScopeWire.ProfileRead, ScopeWire.RecordsWrite);
        string clientId = ClientIdPattern().Match(html).Value;
        string appId = AppId(html);

        string before = await (await AuthorizeAsync(client, clientId,
            ScopeWire.ProfileRead + " " + ScopeWire.RecordsWrite)).Content.ReadAsStringAsync();
        Assert.Contains("value=\"profile.read\"", before);
        Assert.DoesNotContain("value=\"records.write\"", before);

        HttpClient adminClient = factory.NewClient();
        AsUser(adminClient, admin);
        HttpResponseMessage approve = await adminClient.PostAsync($"/console/apps/{appId}/review",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["decision"] = "approve" }));
        Assert.Equal(HttpStatusCode.Redirect, approve.StatusCode);

        string after = await (await AuthorizeAsync(client, clientId,
            ScopeWire.ProfileRead + " " + ScopeWire.RecordsWrite)).Content.ReadAsStringAsync();
        Assert.Contains("value=\"records.write\"", after);
    }

    [Fact]
    public async Task RotatingTheSecretInvalidatesTheOldOne()
    {
        factory.ResetDatabase();
        User owner = await CreateUserAsync("console-rotate");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);
        (_, string html) = await CreateAppAsync(client, "换钥应用", "Confidential", ScopeWire.ProfileRead);
        string clientId = ClientIdPattern().Match(html).Value;
        string secret = SecretPattern().Match(html).Groups[1].Value;
        string appId = AppId(html);

        HttpResponseMessage rotate = await client.PostAsync($"/console/apps/{appId}/secret",
            new FormUrlEncodedContent([]));
        string newSecret = SecretPattern().Match(await rotate.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEmpty(newSecret);
        Assert.NotEqual(secret, newSecret);

        Assert.Equal(HttpStatusCode.Unauthorized, await DeviceAuthAsync(clientId, secret));
        Assert.Equal(HttpStatusCode.OK, await DeviceAuthAsync(clientId, newSecret));
    }

    private async Task<HttpStatusCode> DeviceAuthAsync(string clientId, string secret)
    {
        using HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        HttpResponseMessage response = await client.PostAsync("/oauth/device_authorization",
            new FormUrlEncodedContent(new Dictionary<string, string> { ["scope"] = ScopeWire.ProfileRead }));
        return response.StatusCode;
    }

    [Fact]
    public async Task DeletingAnAppRemovesItsAuthorizations()
    {
        factory.ResetDatabase();
        User owner = await CreateUserAsync("console-delete");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);
        (_, string html) = await CreateAppAsync(client, "删除应用", "Confidential", ScopeWire.ProfileRead);
        string clientId = ClientIdPattern().Match(html).Value;
        string appId = AppId(html);

        HttpResponseMessage deleted = await client.PostAsync($"/console/apps/{appId}/delete",
            new FormUrlEncodedContent([]));
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);

        using IServiceScope check = factory.Services.CreateScope();
        ProberDbContext db = check.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.False(await db.Apps.AnyAsync(x => x.ClientId == clientId));
        Assert.False(await db.Authorizations.AnyAsync(x =>
            x.App!.ClientId == clientId && x.UserId == owner.Id));
    }

    [Fact]
    public async Task ValidationAndOwnershipAreEnforced()
    {
        factory.ResetDatabase();
        User owner = await CreateUserAsync("console-validation");
        User stranger = await CreateUserAsync("console-stranger");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        (HttpResponseMessage tooLong, _) = await CreateAppAsync(client, new string('名', 21), "Public");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        List<KeyValuePair<string, string>> many =
        [
            new("name", "多回调"),
            new("deployment_kind", "Public"),
            new("redirect_uris", string.Join('\n', Enumerable.Range(0, 11)
                .Select(i => $"https://app.example/{i}"))),
        ];

        HttpResponseMessage eleven = await client.PostAsync("/console/apps", new FormUrlEncodedContent(many));
        Assert.Equal(HttpStatusCode.BadRequest, eleven.StatusCode);

        (_, string html) = await CreateAppAsync(client, "归属应用", "Public", ScopeWire.ProfileRead);
        string appId = AppId(html);

        HttpClient other = factory.NewClient();
        AsUser(other, stranger);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/console/apps/{appId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsync($"/console/apps/{appId}/delete", new FormUrlEncodedContent([]))).StatusCode);
    }
}
