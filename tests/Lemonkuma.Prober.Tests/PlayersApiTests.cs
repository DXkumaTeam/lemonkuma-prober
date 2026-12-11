using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Lemonkuma.Prober.Sync;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;
using CommonRecord = Lemonkuma.Prober.Common.Record;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;
using EState = Lemonkuma.Prober.Persistence.ProviderLinkState;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class PlayersApiTests(SyncFactory factory) : IClassFixture<SyncFactory>
{
    private async Task<User> CreateUserAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "players-" + Guid.NewGuid().ToString("N") };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private async Task LinkAsync(User user, ProberType provider,
        EState state = EState.Active, string? subject = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        context.ProviderLinks.Add(new ELink
        {
            UserId = user.Id,
            Provider = provider,
            Subject = subject ?? "subject-" + user.Id,
            State = state,
        });
        await context.SaveChangesAsync();
    }

    private async Task SyncAsync(User user, ProberType provider = ProberType.Lxns)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<RecordSyncService>()
            .SyncProviderAsync(user.Id, provider, true);
    }

    private async Task<string> PersonalTokenAsync(User user)
    {
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage response = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent([]));
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString()!;
    }

    private async Task<App> CreateAppAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        App app = new()
        {
            ClientId = "players-" + Guid.NewGuid().ToString("N"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "players",
        };
        context.Apps.Add(app);
        await context.SaveChangesAsync();
        return app;
    }

    private async Task<string> AppTokenAsync(User user, App app, Scope[] scopes, string? subjectRef = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        PersistenceAuthorization? existing = await context.Authorizations
            .Include(x => x.Scopes)
            .SingleOrDefaultAsync(x => x.UserId == user.Id && x.AppId == app.Id);
        PersistenceAuthorization authorization;
        if (existing is null)
        {
            authorization = new() { UserId = user.Id, AppId = app.Id, SubjectRef = subjectRef };
            context.Authorizations.Add(authorization);
        }
        else
        {
            authorization = existing;
            authorization.SubjectRef ??= subjectRef;
        }

        foreach (Scope scope_ in scopes)
        {
            if (authorization.Scopes.All(x => x.Scope != scope_))
            {
                AuthorizationScope row = new() { AuthorizationId = authorization.Id, Scope = scope_ };
                context.Set<AuthorizationScope>().Add(row);
                authorization.Scopes.Add(row);
            }
        }

        await context.SaveChangesAsync();

        AccessTokenService tokens = scope.ServiceProvider.GetRequiredService<AccessTokenService>();
        return await tokens.IssueAsync(user, app, authorization, scopes, TimeSpan.FromMinutes(5),
            OAuthFactory.Issuer);
    }

    private HttpClient Bearer(string token)
    {
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(HttpClient client, string path)
    {
        using HttpResponseMessage response = await client.GetAsync(path);
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        return (response.StatusCode, document.RootElement.Clone());
    }

    [Fact]
    public async Task MeReturnsTheSnapshotAsACommonUser()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("本人");
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("本人", body.GetProperty("name").GetString());
        Assert.Equal("lxns", body.GetProperty("prober").GetString());
        Assert.Equal(15500, body.GetProperty("dxRating").GetInt32());
        Assert.False(body.GetProperty("mayMasked").GetBoolean());
        Assert.Contains("/icon/1.png", body.GetProperty("iconUrl").GetString());
    }

    [Fact]
    public async Task OtherProfileCarriesMayMasked()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User caller = await CreateUserAsync();
        User owner = await CreateUserAsync();
        await LinkAsync(owner, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("他人");
        await SyncAsync(owner);
        // Give the owner a ref under the app.
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Add(new PersistenceAuthorization
            {
                UserId = owner.Id, AppId = app.Id, SubjectRef = "ref:owner",
            });
            await context.SaveChangesAsync();
        }

        string callerToken = await AppTokenAsync(caller, app, [Scope.ProfileRead]);
        HttpClient client = Bearer(callerToken);
        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/ref:owner/profile");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("他人", body.GetProperty("name").GetString());
        Assert.True(body.GetProperty("mayMasked").GetBoolean());
    }

    [Fact]
    public async Task NeedsPermissionMasksOthersButNotSelf()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User caller = await CreateUserAsync();
        User owner = await CreateUserAsync();
        await LinkAsync(owner, ProberType.Lxns);
        await LinkAsync(owner, ProberType.DivingFish, EState.NeedsPermission);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("受限");
        await SyncAsync(owner);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Add(new PersistenceAuthorization
            {
                UserId = owner.Id, AppId = app.Id, SubjectRef = "ref:owner",
            });
            await context.SaveChangesAsync();
        }

        HttpClient other = Bearer(await AppTokenAsync(caller, app, [Scope.ProfileRead]));
        (HttpStatusCode maskedStatus, JsonElement masked) = await GetAsync(other, "/players/ref:owner/profile");
        Assert.Equal(HttpStatusCode.Forbidden, maskedStatus);
        Assert.Equal("MASKED", masked.GetProperty("code").GetString());

        HttpClient self = Bearer(await PersonalTokenAsync(owner));
        (HttpStatusCode selfStatus, JsonElement selfBody) = await GetAsync(self, "/players/me");
        Assert.Equal(HttpStatusCode.OK, selfStatus);
        Assert.Equal("受限", selfBody.GetProperty("name").GetString());
    }

    [Fact]
    public async Task BestsAreOrderedByRatingAndCarryCommonRecords()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("bests",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic) with { DXRating = 100 },
            FakeSnapshots.Record(102, ChartType.DX, Difficulty.Expert) with { DXRating = 300 },
            FakeSnapshots.Record(103, ChartType.Standard, Difficulty.Master) with { DXRating = 200 });
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me/bests");

        Assert.Equal(HttpStatusCode.OK, status);
        int[] ratings = body.EnumerateArray().Select(x => x.GetProperty("dxRating").GetInt32()).ToArray();
        Assert.Equal([300, 200, 100], ratings);
        Assert.Equal("song-102", body[0].GetProperty("chart").GetProperty("song").GetProperty("title").GetString());
        Assert.Equal("绿", body[2].GetProperty("chart").GetProperty("difficulty").GetString());
    }

    [Fact]
    public async Task BestsRequireTheirOwnScope()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("scope");
        await SyncAsync(user);
        HttpClient client = Bearer(await AppTokenAsync(user, app, [Scope.ProfileRead]));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me/bests");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task FailedFirstPullAnswersUpstreamErrorAndKeepsFailing()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.FailNext = new Lxns.LxnsApiException(
            Lxns.LxnsApiError.RateLimited, "busy", (HttpStatusCode)429);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode firstStatus, JsonElement first) = await GetAsync(client, "/players/me");
        Assert.Equal(HttpStatusCode.BadGateway, firstStatus);
        Assert.Equal("UPSTREAM_ERROR", first.GetProperty("code").GetString());

        factory.Upstream.Lxns.FailNext = new Lxns.LxnsApiException(
            Lxns.LxnsApiError.RateLimited, "busy", (HttpStatusCode)429);
        (HttpStatusCode secondStatus, JsonElement second) = await GetAsync(client, "/players/me");
        Assert.Equal(HttpStatusCode.BadGateway, secondStatus);
        Assert.Equal("UPSTREAM_ERROR", second.GetProperty("code").GetString());
    }

    [Fact]
    public async Task DelayedPullTimesOutAndIsRetriedOnce()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        RecordingHandler handler = new();
        handler.DelayThenRespond(TimeSpan.FromMilliseconds(400));
        handler.DelayThenRespond(TimeSpan.FromMilliseconds(400));
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;
        factory.Sources.Timeout = TimeSpan.FromMilliseconds(100);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me");

        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal("UPSTREAM_ERROR", body.GetProperty("code").GetString());
        // One player request per attempt: the timeout is retried once, then surfaces upstream error.
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ServerErrorIsRetriedOnceThenSucceeds()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.DivingFish);
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.InternalServerError, """{"status":"error","message":"boom"}""");
        handler.Respond(json: """
            {"username":"u","rating":15000,"additional_rating":0,"nickname":"df-retry","plate":"","records":[]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("df-retry", body.GetProperty("name").GetString());
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task RateLimitedPullIsNotRetried()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.DivingFish);
        RecordingHandler handler = new();
        handler.Respond((HttpStatusCode)429, """{"status":"error","message":"busy"}""");
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me");

        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Equal("UPSTREAM_ERROR", body.GetProperty("code").GetString());
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AllThreeEndpointsRequireAToken()
    {
        factory.ResetAll();
        HttpClient client = factory.NewClient();

        foreach (string path in new[]
                 {
                     "/players/me", "/players/ref:any/profile", "/players/ref:any/bests",
                     "/players/me/records", "/players/me/records/all",
                     "/players/ref:any/records", "/players/ref:any/records/all",
                     "/players/me/records/101", "/players/ref:any/records/101",
                 })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(client, path);
            Assert.Equal(HttpStatusCode.Unauthorized, status);
            Assert.Equal("UNAUTHENTICATED", body.GetProperty("code").GetString());
            Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("request_id").GetString()));
        }
    }

    [Fact]
    public async Task QuotaExhaustionIsRateLimited()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User user = await CreateUserAsync();
        DateTimeOffset now = factory.Clock.GetUtcNow();
        DateTimeOffset day = new(now.UtcDateTime.Date, TimeSpan.Zero);
        DateTimeOffset minute = new(now.UtcDateTime.AddTicks(-(now.UtcDateTime.Ticks % TimeSpan.TicksPerMinute)),
            TimeSpan.Zero);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.QuotaCounters.Add(new QuotaCounter
            {
                AppId = app.Id,
                UserId = user.Id,
                Kind = QuotaKind.DataUser,
                WindowStart = day,
                LastMinute = minute.AddMinutes(-1),
                Count = 200,
            });
            await context.SaveChangesAsync();
        }

        HttpClient client = Bearer(await AppTokenAsync(user, app, [Scope.ProfileRead, Scope.RecordsRead]));
        foreach (string path in new[]
                 {
                     "/players/me", "/players/ref:any/profile", "/players/ref:any/bests",
                     "/players/me/records", "/players/me/records/all",
                     "/players/ref:any/records", "/players/ref:any/records/all",
                     "/players/me/records/101", "/players/ref:any/records/101",
                 })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(client, path);
            Assert.Equal((HttpStatusCode)429, status);
            Assert.Equal("RATE_LIMITED", body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MeMatchesTheCallersOwnRef()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("一致",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await SyncAsync(user);

        HttpClient client = Bearer(await AppTokenAsync(user, app, [Scope.ProfileRead], "ref:self"));
        (HttpStatusCode meStatus, JsonElement me) = await GetAsync(client, "/players/me");
        (HttpStatusCode refStatus, JsonElement byRef) = await GetAsync(client, "/players/ref:self/profile");

        Assert.Equal(HttpStatusCode.OK, meStatus);
        Assert.Equal(HttpStatusCode.OK, refStatus);
        Assert.Equal(me.GetProperty("name").GetString(), byRef.GetProperty("name").GetString());
        Assert.Equal(me.GetProperty("dxRating").GetInt32(), byRef.GetProperty("dxRating").GetInt32());
        Assert.False(me.GetProperty("mayMasked").GetBoolean());
        Assert.False(byRef.GetProperty("mayMasked").GetBoolean());
    }

    [Fact]
    public async Task BestsAreCappedAtFifty()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        CommonRecord[] records = Enumerable.Range(1, 55)
            .Select(i => FakeSnapshots.Record(i, ChartType.Standard, Difficulty.Basic) with { DXRating = i })
            .ToArray();
        factory.Upstream.Lxns.Next = FakeSnapshots.With("cap", records);
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me/bests");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(50, body.GetArrayLength());
        Assert.Equal(55, body[0].GetProperty("dxRating").GetInt32());
        Assert.Equal(6, body[49].GetProperty("dxRating").GetInt32());
    }

    [Fact]
    public async Task MaskedTargetAlsoMasksBests()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User caller = await CreateUserAsync();
        User owner = await CreateUserAsync();
        await LinkAsync(owner, ProberType.Lxns);
        await LinkAsync(owner, ProberType.DivingFish, EState.NeedsPermission);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("受限",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await SyncAsync(owner);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Add(new PersistenceAuthorization
            {
                UserId = owner.Id, AppId = app.Id, SubjectRef = "ref:owner",
            });
            await context.SaveChangesAsync();
        }

        HttpClient other = Bearer(await AppTokenAsync(caller, app, [Scope.RecordsRead]));
        (HttpStatusCode maskedStatus, JsonElement masked) = await GetAsync(other, "/players/ref:owner/bests");
        Assert.Equal(HttpStatusCode.Forbidden, maskedStatus);
        Assert.Equal("MASKED", masked.GetProperty("code").GetString());

        HttpClient visible = other;
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.ProviderLinks.RemoveRange(context.ProviderLinks.Where(
                x => x.UserId == owner.Id && x.State == EState.NeedsPermission));
            await context.SaveChangesAsync();
        }

        (HttpStatusCode status, JsonElement body) = await GetAsync(visible, "/players/ref:owner/bests");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Single(body.EnumerateArray());
    }

    [Fact]
    public async Task RecordPagesAreBoundedAndOutOfRangeIsEmpty()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        CommonRecord[] records = Enumerable.Range(1, 60)
            .Select(i => FakeSnapshots.Record(i, ChartType.Standard, Difficulty.Basic))
            .ToArray();
        factory.Upstream.Lxns.Next = FakeSnapshots.With("pages", records);
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode firstStatus, JsonElement first) = await GetAsync(client, "/players/me/records");
        Assert.Equal(HttpStatusCode.OK, firstStatus);
        Assert.Equal(50, first.GetArrayLength());
        Assert.Equal(1, first[0].GetProperty("chart").GetProperty("song").GetProperty("id").GetInt32());
        Assert.Equal(50, first[49].GetProperty("chart").GetProperty("song").GetProperty("id").GetInt32());

        (HttpStatusCode secondStatus, JsonElement second) = await GetAsync(client, "/players/me/records?page=2");
        Assert.Equal(HttpStatusCode.OK, secondStatus);
        Assert.Equal(10, second.GetArrayLength());
        Assert.Equal(60, second[9].GetProperty("chart").GetProperty("song").GetProperty("id").GetInt32());

        (HttpStatusCode thirdStatus, JsonElement third) = await GetAsync(client, "/players/me/records?page=3");
        Assert.Equal(HttpStatusCode.OK, thirdStatus);
        Assert.Empty(third.EnumerateArray());
    }

    [Fact]
    public async Task InvalidPageIsRejected()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("invalid");
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        foreach (string page in new[] { "abc", "0", "-2" })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(client, $"/players/me/records?page={page}");
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("INVALID_ARGUMENT", body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task AllMatchesTheFullPageSetAndIsOrdered()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        CommonRecord[] records = Enumerable.Range(1, 60)
            .Select(i => FakeSnapshots.Record(i, ChartType.Standard, Difficulty.Basic))
            .ToArray();
        factory.Upstream.Lxns.Next = FakeSnapshots.With("all", records);
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me/records/all");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(60, body.GetArrayLength());
        int[] ids = body.EnumerateArray()
            .Select(x => x.GetProperty("chart").GetProperty("song").GetProperty("id").GetInt32()).ToArray();
        Assert.Equal(Enumerable.Range(1, 60), ids);

        int paged = 0;
        for (int page = 1; page <= 2; page++)
        {
            (_, JsonElement chunk) = await GetAsync(client, $"/players/me/records?page={page}");
            paged += chunk.GetArrayLength();
        }

        Assert.Equal(body.GetArrayLength(), paged);
    }

    [Fact]
    public async Task EmptyRecordsAreAnEmptyArray()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("empty");
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me/records");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body.EnumerateArray());

        (HttpStatusCode allStatus, JsonElement all) = await GetAsync(client, "/players/me/records/all");
        Assert.Equal(HttpStatusCode.OK, allStatus);
        Assert.Empty(all.EnumerateArray());
    }

    [Fact]
    public async Task RecordsEndpointsEnforceTheirScope()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("scope");
        await SyncAsync(user);
        HttpClient client = Bearer(await AppTokenAsync(user, app, [Scope.ProfileRead]));

        foreach (string path in new[] { "/players/me/records", "/players/me/records/all" })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(client, path);
            Assert.Equal(HttpStatusCode.Forbidden, status);
            Assert.Equal("FORBIDDEN", body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task MaskedTargetAlsoMasksRecords()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User caller = await CreateUserAsync();
        User owner = await CreateUserAsync();
        await LinkAsync(owner, ProberType.Lxns);
        await LinkAsync(owner, ProberType.DivingFish, EState.NeedsPermission);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("masked",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await SyncAsync(owner);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Add(new PersistenceAuthorization
            {
                UserId = owner.Id, AppId = app.Id, SubjectRef = "ref:owner",
            });
            await context.SaveChangesAsync();
        }

        HttpClient other = Bearer(await AppTokenAsync(caller, app, [Scope.RecordsRead]));
        foreach (string path in new[] { "/players/ref:owner/records", "/players/ref:owner/records/all" })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(other, path);
            Assert.Equal(HttpStatusCode.Forbidden, status);
            Assert.Equal("MASKED", body.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task AmbiguousSongNeedsAnExplicitType()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("amb",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic),
            FakeSnapshots.Record(101, ChartType.DX, Difficulty.Basic),
            FakeSnapshots.Record(202, ChartType.Standard, Difficulty.Expert));
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode ambiguousStatus, JsonElement ambiguous) =
            await GetAsync(client, "/players/me/records/101");
        Assert.Equal(HttpStatusCode.Conflict, ambiguousStatus);
        Assert.Equal("AMBIGUOUS_SONG", ambiguous.GetProperty("code").GetString());
        Assert.Equal(101, ambiguous.GetProperty("details").GetProperty("song_id").GetInt32());
        string[] options = ambiguous.GetProperty("details").GetProperty("options")
            .EnumerateArray().Select(x => x.GetString()!).ToArray();
        Assert.Equal(["dx", "standard"], options);

        (HttpStatusCode sdStatus, JsonElement sd) = await GetAsync(client, "/players/me/records/101?song_type=standard");
        Assert.Equal(HttpStatusCode.OK, sdStatus);
        Assert.Equal(0, sd.GetProperty("chart").GetProperty("song").GetProperty("type").GetInt32());

        (HttpStatusCode dxStatus, JsonElement dx) = await GetAsync(client, "/players/me/records/101?song_type=dx");
        Assert.Equal(HttpStatusCode.OK, dxStatus);
        Assert.Equal(1, dx.GetProperty("chart").GetProperty("song").GetProperty("type").GetInt32());

        (HttpStatusCode aliasStatus, _) = await GetAsync(client, "/players/me/records/101?song_type=sd");
        Assert.Equal(HttpStatusCode.OK, aliasStatus);

        (HttpStatusCode uniqueStatus, _) = await GetAsync(client, "/players/me/records/202");
        Assert.Equal(HttpStatusCode.OK, uniqueStatus);
    }

    [Fact]
    public async Task SingleRecordRejectsBadInputAndMissingRows()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        await LinkAsync(user, ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("single",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await SyncAsync(user);
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        foreach (string path in new[]
                 {
                     "/players/me/records/abc", "/players/me/records/-1",
                     "/players/me/records/101?song_type=foo",
                 })
        {
            (HttpStatusCode status, JsonElement body) = await GetAsync(client, path);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            Assert.Equal("INVALID_ARGUMENT", body.GetProperty("code").GetString());
        }

        (HttpStatusCode missingStatus, JsonElement missing) = await GetAsync(client, "/players/me/records/999");
        Assert.Equal(HttpStatusCode.NotFound, missingStatus);
        Assert.Equal("NOT_FOUND", missing.GetProperty("code").GetString());
    }

    [Fact]
    public async Task SingleRecordEnforcesScopeAndMasking()
    {
        factory.ResetAll();
        App app = await CreateAppAsync();
        User caller = await CreateUserAsync();
        User owner = await CreateUserAsync();
        await LinkAsync(owner, ProberType.Lxns);
        await LinkAsync(owner, ProberType.DivingFish, EState.NeedsPermission);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("one",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await SyncAsync(owner);
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Add(new PersistenceAuthorization
            {
                UserId = owner.Id, AppId = app.Id, SubjectRef = "ref:owner",
            });
            await context.SaveChangesAsync();
        }

        HttpClient profileOnly = Bearer(await AppTokenAsync(caller, app, [Scope.ProfileRead]));
        (HttpStatusCode scopeStatus, JsonElement scopeBody) =
            await GetAsync(profileOnly, "/players/ref:owner/records/101");
        Assert.Equal(HttpStatusCode.Forbidden, scopeStatus);
        Assert.Equal("FORBIDDEN", scopeBody.GetProperty("code").GetString());

        HttpClient reader = Bearer(await AppTokenAsync(caller, app, [Scope.RecordsRead]));
        (HttpStatusCode maskedStatus, JsonElement maskedBody) =
            await GetAsync(reader, "/players/ref:owner/records/101");
        Assert.Equal(HttpStatusCode.Forbidden, maskedStatus);
        Assert.Equal("MASKED", maskedBody.GetProperty("code").GetString());

        HttpClient self = Bearer(await PersonalTokenAsync(owner));
        (HttpStatusCode selfStatus, _) = await GetAsync(self, "/players/me/records/101");
        Assert.Equal(HttpStatusCode.OK, selfStatus);
    }

    [Fact]
    public async Task UserWithoutLinkHasNoProfile()
    {
        factory.ResetAll();
        User user = await CreateUserAsync();
        HttpClient client = Bearer(await PersonalTokenAsync(user));

        (HttpStatusCode status, JsonElement body) = await GetAsync(client, "/players/me");
        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());

        foreach (string path in new[]
                 {
                     "/players/ref:any/profile", "/players/ref:any/bests",
                     "/players/ref:any/records", "/players/ref:any/records/all",
                     "/players/me/records/101", "/players/ref:any/records/101",
                 })
        {
            (HttpStatusCode refStatus, JsonElement refBody) = await GetAsync(client, path);
            Assert.Equal(HttpStatusCode.NotFound, refStatus);
            Assert.Equal("NOT_FOUND", refBody.GetProperty("code").GetString());
        }
    }
}
