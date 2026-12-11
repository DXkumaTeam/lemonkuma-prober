using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Lemonkuma.Prober.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class FakeKeyProbe : ILxnsKeyProbe
{
    private long _nextFriendCode = 4242;

    public HashSet<string> Valid { get; } = ["good-key", "good-key-2"];
    public long FriendCode { get; private set; } = 4242;

    public Task<Lxns.Models.Player> VerifyAsync(string personalKey, CancellationToken cancellationToken = default)
    {
        if (!Valid.Contains(personalKey))
        {
            throw new LxnsApiException(LxnsApiError.Unauthorized, "key rejected",
                HttpStatusCode.Unauthorized);
        }

        return Task.FromResult(new Lxns.Models.Player
        {
            Name = "imported",
            DXRating = 15000,
            FriendCode = FriendCode,
            GradeRank = Lxns.Enums.GradeRank.Beginner,
            ClassRank = ClassRank.B5,
            Star = 0,
        });
    }

    public void Reset()
    {
        FriendCode = ++_nextFriendCode;
    }
}

public sealed class ImportFactory : SyncFactory
{
    public FakeKeyProbe Probe { get; } = new();

    public new void ResetAll()
    {
        base.ResetAll();
        Probe.Reset();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ILxnsKeyProbe>();
            services.AddSingleton<ILxnsKeyProbe>(Probe);
        });
    }
}

public sealed class LxnsImportTests(ImportFactory factory) : IClassFixture<ImportFactory>
{
    private async Task<(App App, User User, string Token)> CreateBoundAsync(string externalId,
        params Scope[] scopes)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        App app = new()
        {
            ClientId = "imp-" + Guid.NewGuid().ToString("N"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "import",
        };
        User user = new() { DisplayName = "imp-" + Guid.NewGuid().ToString("N") };
        PersistenceAuthorization authorization = new()
        {
            User = user,
            AppId = app.Id,
            SubjectRef = UserDirectory.RefFor(app.ClientId, externalId),
        };
        foreach (Scope grant in scopes.Length == 0 ? [Scope.RecordsWrite] : scopes)
        {
            authorization.Scopes.Add(new AuthorizationScope { Scope = grant });
        }

        context.Apps.Add(app);
        context.Users.Add(user);
        context.Authorizations.Add(authorization);
        await context.SaveChangesAsync();

        AccessTokenService tokens = scope.ServiceProvider.GetRequiredService<AccessTokenService>();
        string token = await tokens.IssueAsync(user, app, authorization, scopes.Length == 0
            ? [Scope.RecordsWrite]
            : scopes, TimeSpan.FromMinutes(5), OAuthFactory.Issuer);
        return (app, user, token);
    }

    private HttpClient Bearer(string token)
    {
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static HttpContent Body(string? externalId, string? personalToken) =>
        new StringContent(JsonSerializer.Serialize(new
        {
            external_id = externalId,
            personal_token = personalToken,
        }), Encoding.UTF8, "application/json");

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ImportAsync(HttpClient client,
        HttpContent content)
    {
        using HttpResponseMessage response = await client.PostAsync("/links/lxns/import", content);
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        return (response.StatusCode, document.RootElement.Clone());
    }

    [Fact]
    public async Task ValidKeyIsVerifiedEncryptedAndStored()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-1");
        long friendCode = factory.Probe.FriendCode;
        HttpClient client = Bearer(token);

        (HttpStatusCode status, JsonElement body) =
            await ImportAsync(client, Body("qq-1", "good-key"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("imported").GetBoolean());
        Assert.Equal($"key:{friendCode}", body.GetProperty("subject").GetString());
        Assert.Equal("Active", body.GetProperty("state").GetString());

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        ProviderLink link = await context.ProviderLinks.SingleAsync(x => x.UserId == user.Id);
        Assert.Equal(CredentialKind.PersonalKey, link.CredentialKind);
        Assert.Equal(ProviderLinkState.Active, link.State);
        Assert.NotEqual("good-key", link.ProtectedRefreshToken);
        Assert.Equal("good-key",
            scope.ServiceProvider.GetRequiredService<SecretProtector>().Unprotect(link.ProtectedRefreshToken!));
    }

    [Fact]
    public async Task InvalidKeyIsRejectedWithoutARow()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-bad");
        HttpClient client = Bearer(token);

        (HttpStatusCode status, JsonElement body) = await ImportAsync(client, Body("qq-bad", "bad-key"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("INVALID_ARGUMENT", body.GetProperty("code").GetString());
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.False(await context.ProviderLinks.AnyAsync(x => x.UserId == user.Id));
    }

    [Fact]
    public async Task AnOAuthLinkIsNotOverwritten()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-oauth");
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            SecretProtector protector = scope.ServiceProvider.GetRequiredService<SecretProtector>();
            context.ProviderLinks.Add(new ProviderLink
            {
                UserId = user.Id,
                Provider = ProberType.Lxns,
                Subject = "sub:7",
                State = ProviderLinkState.Active,
                CredentialKind = CredentialKind.OAuth,
                ProtectedRefreshToken = protector.Protect("refresh"),
            });
            await context.SaveChangesAsync();
        }

        HttpClient client = Bearer(token);
        (HttpStatusCode status, JsonElement body) = await ImportAsync(client, Body("qq-oauth", "good-key"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("imported").GetBoolean());
        Assert.Equal("oauth_link_exists", body.GetProperty("reason").GetString());
        using IServiceScope check = factory.Services.CreateScope();
        ProberDbContext db = check.ServiceProvider.GetRequiredService<ProberDbContext>();
        ProviderLink link = await db.ProviderLinks.SingleAsync(x => x.UserId == user.Id);
        Assert.Equal(CredentialKind.OAuth, link.CredentialKind);
        Assert.Equal("sub:7", link.Subject);
    }

    [Fact]
    public async Task ReimportingReplacesTheStoredKey()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-re");
        HttpClient client = Bearer(token);
        await ImportAsync(client, Body("qq-re", "good-key"));

        (HttpStatusCode status, _) = await ImportAsync(client, Body("qq-re", "good-key-2"));

        Assert.Equal(HttpStatusCode.OK, status);
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        ProviderLink link = await context.ProviderLinks.SingleAsync(x => x.UserId == user.Id);
        Assert.Equal("good-key-2",
            scope.ServiceProvider.GetRequiredService<SecretProtector>().Unprotect(link.ProtectedRefreshToken!));
    }

    [Fact]
    public async Task PersonalTokensAndUnknownRefsAndMissingFieldsAreRejected()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-reject");

        HttpClient personal = factory.NewClient();
        personal.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage issued = await personal.PostAsync("/api/personal-token", new FormUrlEncodedContent([]));
        using JsonDocument document = JsonDocument.Parse(await issued.Content.ReadAsStringAsync());
        personal.DefaultRequestHeaders.Remove("X-Kuma-User");
        personal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            document.RootElement.GetProperty("token").GetString());

        (HttpStatusCode personalStatus, JsonElement personalBody) =
            await ImportAsync(personal, Body("qq-reject", "good-key"));
        Assert.Equal(HttpStatusCode.Forbidden, personalStatus);
        Assert.Equal("FORBIDDEN", personalBody.GetProperty("code").GetString());

        HttpClient client = Bearer(token);
        (HttpStatusCode unknownStatus, _) = await ImportAsync(client, Body("qq-other", "good-key"));
        Assert.Equal(HttpStatusCode.NotFound, unknownStatus);

        (HttpStatusCode missingStatus, _) = await ImportAsync(client, Body("", null));
        Assert.Equal(HttpStatusCode.BadRequest, missingStatus);
    }

    [Fact]
    public async Task ImportedLinkSyncsWithTheUserTokenHeader()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-sync");
        HttpClient client = Bearer(token);
        await ImportAsync(client, Body("qq-sync", "good-key"));

        RecordingHandler handler = new();
        handler.Respond(json: """
            {"success":true,"code":200,"data":
              {"name":"key-user","rating":15000,"friend_code":4242,"course_rank":0,"class_rank":0,"star":0}}
            """);
        handler.Respond(json: """
            {"success":true,"code":200,"data":[
              {"id":101,"song_name":"h1","level":"13","level_index":0,"type":"standard",
               "achievements":100.5,"dx_score":1400,"dx_star":4,"dx_rating":320,"rate":"sss","fc":"ap","fs":"fs"}]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;

        using IServiceScope scope = factory.Services.CreateScope();
        SyncResult result = await scope.ServiceProvider.GetRequiredService<RecordSyncService>()
            .SyncProviderAsync(user.Id, ProberType.Lxns, true);

        Assert.True(result.Outcome == SyncOutcome.Synced, result.Error);
        Assert.Equal(["good-key", "good-key"], handler.Requests.Select(x => x.UserToken));
        Assert.All(handler.Requests, request => Assert.Null(request.Authorization));
    }

    [Fact]
    public async Task A401OnAPersonalLinkNeedsReexchangeWithoutRetry()
    {
        factory.ResetAll();
        (_, User user, string token) = await CreateBoundAsync("qq-dead");
        HttpClient client = Bearer(token);
        await ImportAsync(client, Body("qq-dead", "good-key"));

        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Unauthorized, """
            {"success":false,"code":401,"message":"invalid token"}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;

        using IServiceScope scope = factory.Services.CreateScope();
        SyncResult result = await scope.ServiceProvider.GetRequiredService<RecordSyncService>()
            .SyncProviderAsync(user.Id, ProberType.Lxns, true);

        Assert.Equal(SyncOutcome.Failed, result.Outcome);
        Assert.Single(handler.Requests);
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Equal(ProviderLinkState.NeedsReexchange,
            (await context.ProviderLinks.SingleAsync(x => x.UserId == user.Id)).State);
    }
}
