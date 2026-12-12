using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class ConsoleTests(OAuthFactory factory) : IClassFixture<OAuthFactory>
{
    private static void AsUser(HttpClient client, User user)
    {
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
    }

    private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    private async Task<HttpResponseMessage> CreateAppAsync(HttpClient client, string name, string kind,
        params string[] scopes) =>
        await client.PostAsJsonAsync("/api/apps", new
        {
            name,
            description = "控制台描述",
            homepage = "",
            deploymentKind = kind,
            redirectUris = new[] { "https://app.example/callback" },
            scopes,
        });

    private static async Task<HttpResponseMessage> AuthorizeAsync(HttpClient client, string clientId,
        string scope)
    {
        string verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        string challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        string url = "/api/authorize?response_type=code&state=st&client_id=" + Uri.EscapeDataString(clientId) +
            "&redirect_uri=" + Uri.EscapeDataString("https://app.example/callback") +
            "&code_challenge=" + challenge + "&scope=" + Uri.EscapeDataString(scope);
        return await client.GetAsync(url);
    }

    [Fact]
    public async Task ConsoleNeedsLogin()
    {
        factory.ResetDatabase();
        HttpResponseMessage response = await factory.NewClient().GetAsync("/api/apps");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using JsonDocument document = await ReadAsync(response);
        Assert.Equal("请先登录。", document.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task CreationShowsTheSecretOnceAndTheConsentPageShowsTheApp()
    {
        factory.ResetDatabase();
        User owner = await factory.CreateUserAsync("console-owner");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        HttpResponseMessage response = await CreateAppAsync(client, "只读应用", "Confidential",
            ScopeWire.ProfileRead);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        string clientId;
        string secret;
        Guid appId;
        using (JsonDocument document = await ReadAsync(response))
        {
            clientId = document.RootElement.GetProperty("clientId").GetString()!;
            secret = document.RootElement.GetProperty("secret").GetString()!;
            appId = document.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("Approved", document.RootElement.GetProperty("reviewState").GetString());
        }

        Assert.NotEmpty(clientId);
        Assert.NotEmpty(secret);

        HttpResponseMessage edit = await client.GetAsync($"/api/apps/{appId}");
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        using (JsonDocument document = await ReadAsync(edit))
        {
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("secret").ValueKind);
		}

		HttpResponseMessage list = await client.GetAsync("/api/apps");
		using (JsonDocument document = await ReadAsync(list))
		{
			JsonElement owned = document.RootElement.GetProperty("owned")[0];
			Assert.Equal(ScopeWire.ProfileRead, owned.GetProperty("scopes")[0].GetString());
			Assert.Equal("https://app.example/callback", owned.GetProperty("redirectUris")[0].GetString());
		}

        HttpResponseMessage consent = await AuthorizeAsync(client, clientId, ScopeWire.ProfileRead);
        Assert.Equal(HttpStatusCode.OK, consent.StatusCode);
        using (JsonDocument document = await ReadAsync(consent))
        {
            Assert.Equal("只读应用", document.RootElement.GetProperty("app").GetProperty("name").GetString());
            Assert.Equal("控制台描述",
                document.RootElement.GetProperty("app").GetProperty("description").GetString());
            Assert.Equal(ScopeWire.ProfileRead, document.RootElement.GetProperty("scope")[0].GetString());
        }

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
        User owner = await factory.CreateUserAsync("console-writer");
        User admin = await factory.CreateUserAsync("console-admin");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        HttpResponseMessage created = await CreateAppAsync(client, "写应用", "Confidential",
            ScopeWire.ProfileRead, ScopeWire.RecordsWrite);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string clientId;
        Guid appId;
        using (JsonDocument document = await ReadAsync(created))
        {
            clientId = document.RootElement.GetProperty("clientId").GetString()!;
            appId = document.RootElement.GetProperty("id").GetGuid();
            Assert.Equal("Pending", document.RootElement.GetProperty("reviewState").GetString());
        }

        using (JsonDocument before = await ReadAsync(await AuthorizeAsync(client, clientId,
            ScopeWire.ProfileRead + " " + ScopeWire.RecordsWrite)))
        {
            string[] scopes = [.. before.RootElement.GetProperty("scope").EnumerateArray()
                .Select(x => x.GetString()!)];
            Assert.Contains(ScopeWire.ProfileRead, scopes);
            Assert.DoesNotContain(ScopeWire.RecordsWrite, scopes);
        }

        HttpClient adminClient = factory.NewClient();
        AsUser(adminClient, admin);
        HttpResponseMessage approve = await adminClient.PostAsJsonAsync($"/api/apps/{appId}/review",
            new { decision = "approve" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        using JsonDocument after = await ReadAsync(await AuthorizeAsync(client, clientId,
            ScopeWire.ProfileRead + " " + ScopeWire.RecordsWrite));
        string[] afterScopes = [.. after.RootElement.GetProperty("scope").EnumerateArray()
            .Select(x => x.GetString()!)];
        Assert.Contains(ScopeWire.RecordsWrite, afterScopes);
    }

    [Fact]
    public async Task RotatingTheSecretInvalidatesTheOldOne()
    {
        factory.ResetDatabase();
        User owner = await factory.CreateUserAsync("console-rotate");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);
        HttpResponseMessage created = await CreateAppAsync(client, "换钥应用", "Confidential",
            ScopeWire.ProfileRead);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string clientId;
        string secret;
        Guid appId;
        using (JsonDocument document = await ReadAsync(created))
        {
            clientId = document.RootElement.GetProperty("clientId").GetString()!;
            secret = document.RootElement.GetProperty("secret").GetString()!;
            appId = document.RootElement.GetProperty("id").GetGuid();
        }

        HttpResponseMessage rotate = await client.PostAsync($"/api/apps/{appId}/secret",
            new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
        string newSecret;
        using (JsonDocument document = await ReadAsync(rotate))
        {
            newSecret = document.RootElement.GetProperty("secret").GetString()!;
        }

        Assert.NotEmpty(newSecret);
        Assert.NotEqual(secret, newSecret);

        Assert.Equal(HttpStatusCode.Unauthorized, await DeviceAuthAsync(clientId, secret));
        Assert.Equal(HttpStatusCode.OK, await DeviceAuthAsync(clientId, newSecret));
    }

    [Fact]
    public async Task UpdatingReplacesScopesAndUris()
    {
        factory.ResetDatabase();
        User owner = await factory.CreateUserAsync("console-update");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);
        HttpResponseMessage created = await CreateAppAsync(client, "改前", "Public", ScopeWire.ProfileRead);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid appId;
        using (JsonDocument document = await ReadAsync(created))
        {
            appId = document.RootElement.GetProperty("id").GetGuid();
        }

        HttpResponseMessage update = await client.PostAsJsonAsync($"/api/apps/{appId}", new
        {
            name = "改后",
            description = "",
            homepage = "",
            deploymentKind = "Public",
            redirectUris = new[] { "https://app.example/other" },
            scopes = new[] { ScopeWire.RecordsRead },
        });

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        using (JsonDocument document = await ReadAsync(update))
        {
            Assert.Equal("改后", document.RootElement.GetProperty("name").GetString());
            Assert.Equal(ScopeWire.RecordsRead, document.RootElement.GetProperty("scopes")[0].GetString());
            Assert.Equal("https://app.example/other",
                document.RootElement.GetProperty("redirectUris")[0].GetString());
        }

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext db = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Single(await db.Set<AppScope>().Where(x => x.AppId == appId).ToListAsync());
        Assert.Single(await db.Set<AppRedirectUri>().Where(x => x.AppId == appId).ToListAsync());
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
        User owner = await factory.CreateUserAsync("console-delete");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);
        HttpResponseMessage created = await CreateAppAsync(client, "删除应用", "Confidential",
            ScopeWire.ProfileRead);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        string clientId;
        Guid appId;
        using (JsonDocument document = await ReadAsync(created))
        {
            clientId = document.RootElement.GetProperty("clientId").GetString()!;
            appId = document.RootElement.GetProperty("id").GetGuid();
        }

        HttpResponseMessage deleted = await client.PostAsync($"/api/apps/{appId}/delete",
            new StringContent(""));
        Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);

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
        User owner = await factory.CreateUserAsync("console-validation");
        User stranger = await factory.CreateUserAsync("console-stranger");
        HttpClient client = factory.NewClient();
        AsUser(client, owner);

        HttpResponseMessage tooLong = await CreateAppAsync(client, new string('名', 21), "Public");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        HttpResponseMessage eleven = await client.PostAsJsonAsync("/api/apps", new
        {
            name = "多回调",
            deploymentKind = "Public",
            redirectUris = Enumerable.Range(0, 11).Select(i => $"https://app.example/{i}"),
            scopes = Array.Empty<string>(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, eleven.StatusCode);

        HttpResponseMessage created = await CreateAppAsync(client, "归属应用", "Public",
            ScopeWire.ProfileRead);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Guid appId;
        using (JsonDocument document = await ReadAsync(created))
        {
            appId = document.RootElement.GetProperty("id").GetGuid();
        }

        HttpClient other = factory.NewClient();
        AsUser(other, stranger);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/apps/{appId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await other.PostAsync($"/api/apps/{appId}/delete", new StringContent(""))).StatusCode);
    }
}
