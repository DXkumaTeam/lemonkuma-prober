using Fractions;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Lemonkuma.Prober.Sync;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;
using CommonRecord = Lemonkuma.Prober.Common.Record;
using IdentityLink = Lemonkuma.Prober.Authorization.ProviderLink;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

/// <summary>Per-provider programmable source; counts calls, can block or fail once.</summary>
public sealed class FakeSource(ProberType provider) : IProviderSnapshotSource
{
    private int _calls;
    private TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ProberType Provider { get; } = provider;
    public PlayerSnapshot Next { get; set; } = FakeSnapshots.Empty();
    public Exception? FailNext { get; set; }
    public TaskCompletionSource? Gate { get; set; }

    public int Calls => Volatile.Read(ref _calls);

    public Task Entered => _entered.Task;

    public void Reset()
    {
        _calls = 0;
        _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Next = FakeSnapshots.Empty();
        FailNext = null;
        Gate = null;
    }

    public async Task<PlayerSnapshot> FetchAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        _entered.TrySetResult();
        if (Gate is not null)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        if (FailNext is { } failure)
        {
            FailNext = null;
            throw failure;
        }

        return Next;
    }
}

public sealed class FakeUpstream
{
    public FakeSource DivingFish { get; } = new(ProberType.DivingFish);
    public FakeSource Lxns { get; } = new(ProberType.Lxns);

    public FakeSource this[ProberType provider] => provider switch
    {
        ProberType.DivingFish => DivingFish,
        _ => Lxns,
    };

    public void Reset()
    {
        DivingFish.Reset();
        Lxns.Reset();
    }
}

public sealed class SwitchSourceFactory(ProviderAuthorizerResolver authorizers, SecretProtector protector,
    FakeUpstream upstream, IOptions<ProvidersOptions> options)
    : ProviderSnapshotSourceFactory(authorizers, protector, options)
{
    public bool Wire { get; set; }
    public HttpMessageHandler? Handler { get; set; }

    /// <summary>Overrides the configured 3 s upstream timeout so timeout tests stay fast.</summary>
    public TimeSpan? Timeout { get; set; }
    internal FakeAuthorizer DivingFish { get; } = new(ProberType.DivingFish, "df-1", "df-2", "df-3", "df-4");
    internal FakeAuthorizer Lxns { get; } = new(ProberType.Lxns, "lx-1", "lx-2", "lx-3", "lx-4");

    public override IProviderSnapshotSource Create(ProviderLink link)
    {
        IdentityLink identity = new(link.UserId.ToString(), link.Subject);
        TimeSpan timeout = Timeout ??= Authorization.UpstreamRequestPolicy.Timeout(options.Value.RequestTimeoutSeconds);
        if (link.Provider == ProberType.Lxns && link.CredentialKind == CredentialKind.PersonalKey)
        {
            string key = protector.Unprotect(link.ProtectedRefreshToken!);
            return new LxnsPersonalSnapshotSource(key, new StubNormalizer(), new(Handler, timeout));
        }

        return (link.Provider, Wire) switch
        {
            (ProberType.DivingFish, true) => new DivingFishSnapshotSource(
                new DivingFishDataSession(DivingFish, identity, new(Handler, timeout)), new StubNormalizer()),
            (ProberType.Lxns, true) => new LxnsSnapshotSource(
                new LxnsDataSession(Lxns, identity, new(Handler, timeout)), new StubNormalizer()),
            (ProberType.DivingFish, false) => upstream.DivingFish,
            _ => upstream.Lxns,
        };
    }

    public void Reset()
    {
        Wire = false;
        Handler = null;
        Timeout = null;
    }
}

/// <summary>Maps provider models without touching the static song catalogs.</summary>
public sealed class StubNormalizer : IRecordNormalizer
{
    public Common.User Normalize(DivingFish.Models.PlayerData player) => new()
    {
        Prober = ProberType.DivingFish,
        Name = player.Name,
        DXRating = player.DXRating,
        GradeRank = player.GradeRank,
        ClassRank = ClassRank.B5,
        TitleColor = TitleColor.Normal,
        Title = "",
        IconId = 1,
        PlateId = 2,
        FrameId = 3,
    };

    public CommonRecord Normalize(DivingFish.Models.Record record) => Build(record.Id, record.Type switch
    {
        Lemonkuma.Prober.DivingFish.Enums.ChartType.Standard => ChartType.Standard,
        _ => ChartType.DX,
    }, (Difficulty)record.DifficultyIndex, record.Title, record.Level, record.Achievements,
        record.ComboFlag, record.SyncFlag, record.Rank, record.DXScore, record.DXRating);

    public Common.User Normalize(Lemonkuma.Prober.Lxns.Models.Player player) => new()
    {
        Prober = ProberType.Lxns,
        Name = player.Name,
        DXRating = player.DXRating,
        GradeRank = MapGrade(player.GradeRank),
        ClassRank = player.ClassRank,
        TitleColor = player.Title?.Color ?? TitleColor.Normal,
        Title = player.Title?.Name ?? "",
        IconId = 1,
        PlateId = 2,
        FrameId = 3,
    };

    public CommonRecord Normalize(Lemonkuma.Prober.Lxns.Models.Record record) => Build(
        record.Type is Lemonkuma.Prober.Lxns.Enums.ChartType.Standard ? record.Id : record.Id + 10000,
        (ChartType)record.Type, (Difficulty)record.Difficulty, record.Title, record.Level,
        record.Achievements, record.ComboFlag ?? ComboFlag.None, record.SyncFlag ?? SyncFlag.None,
        record.Rank ?? AchievementsRank.D, record.DXScore,
        (int)(record.DXRating ?? Fraction.Zero).ToDecimal());

    private static GradeRank MapGrade(Lemonkuma.Prober.Lxns.Enums.GradeRank rank) => rank switch
    {
        Lemonkuma.Prober.Lxns.Enums.GradeRank.Kaiden => GradeRank.TrueKaiden,
        > Lemonkuma.Prober.Lxns.Enums.GradeRank.Kaiden => (GradeRank)((int)rank - 1),
        _ => (GradeRank)(int)rank,
    };

    private static CommonRecord Build(int songId, ChartType type, Difficulty difficulty, string title,
        string level, Fraction achievements, ComboFlag combo, SyncFlag sync, AchievementsRank rank,
        int dxScore, int dxRating) => new()
    {
        Chart = new()
        {
            Song = new()
            {
                Id = songId,
                Title = title,
                Type = type,
                VersionTitle = "v",
                InCurrentVersion = true,
                AudioUrl = "",
                JacketUrl = "",
            },
            Difficulty = difficulty,
            TotalDXScore = 1500,
            Level = level,
            LevelValue = new Fraction(13),
            Notes = new() { Total = 100, Tap = 90, Hold = 2, Slide = 3, Touch = 3, Break = 2 },
        },
        ComboFlag = combo,
        SyncFlag = sync,
        Rank = rank,
        Achievements = achievements,
        DXScore = dxScore,
        DXScoreRank = 0,
        DXRating = dxRating,
    };
}

public class SyncFactory : OAuthFactory
{
    private SwitchSourceFactory? _sources;

    public FakeUpstream Upstream { get; } = new();

    public SwitchSourceFactory Sources =>
        _sources ??= (SwitchSourceFactory)Services.GetRequiredService<ProviderSnapshotSourceFactory>();

    /// <summary>Clears the database and the programmable sources between tests.</summary>
    public void ResetAll()
    {
        ResetDatabase();
        Upstream.Reset();
        Sources.Reset();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<ProviderSnapshotSourceFactory>();
            services.AddSingleton(Upstream);
            services.AddSingleton<SwitchSourceFactory>();
            services.AddSingleton<ProviderSnapshotSourceFactory>(
                sp => sp.GetRequiredService<SwitchSourceFactory>());
        });
    }
}

public static class FakeSnapshots
{
    public static CommonRecord Record(int songId, ChartType type, Difficulty difficulty, string score = "100.5")
    {
        Fraction achievements = Fraction.FromDecimal(decimal.Parse(score, System.Globalization.CultureInfo.InvariantCulture));
        return new()
        {
            Chart = new()
            {
                Song = new()
                {
                    Id = songId,
                    Title = $"song-{songId}",
                    Type = type,
                    VersionTitle = "CiRCLE",
                    InCurrentVersion = true,
                    AudioUrl = $"https://audio/{songId}",
                    JacketUrl = $"https://jacket/{songId}",
                },
                Difficulty = difficulty,
                TotalDXScore = 1500,
                Level = "13+",
                LevelValue = new Fraction(13),
                Notes = new() { Total = 100, Tap = 90, Hold = 2, Slide = 3, Touch = 3, Break = 2 },
            },
            ComboFlag = ComboFlag.AllPerfect,
            SyncFlag = SyncFlag.FullSync,
            Rank = AchievementsRank.SSS,
            Achievements = achievements,
            DXScore = 1400,
            DXScoreRank = 4,
            DXRating = 320,
        };
    }

    public static PlayerSnapshot Empty(string name = "玩家") => new(Profile(name), []);

    public static PlayerSnapshot With(string name, params CommonRecord[] records) => new(Profile(name), records);

    private static Common.User Profile(string name) => new()
    {
        Prober = ProberType.Lxns,
        Name = name,
        DXRating = 15500,
        TitleColor = TitleColor.Normal,
        Title = "称号",
        GradeRank = GradeRank.TrueKaiden,
        ClassRank = ClassRank.S1,
        IconId = 1,
        PlateId = 2,
        FrameId = 3,
    };
}

public sealed class RecordSyncTests(SyncFactory factory) : IClassFixture<SyncFactory>
{
    private async Task<User> CreateLinkedUserAsync(ProberType provider,
        ProviderLinkState state = ProviderLinkState.Active, string? personalKey = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "sync-" + Guid.NewGuid().ToString("N") };
        context.Users.Add(user);
        context.ProviderLinks.Add(new ProviderLink
        {
            UserId = user.Id,
            Provider = provider,
            Subject = "subject-" + user.Id,
            State = state,
            CredentialKind = personalKey is null ? CredentialKind.OAuth : CredentialKind.PersonalKey,
            ProtectedRefreshToken = personalKey is null
                ? null
                : scope.ServiceProvider.GetRequiredService<SecretProtector>().Protect(personalKey),
        });
        await context.SaveChangesAsync();
        return user;
    }

    private async Task<T> InScopeAsync<T>(Func<RecordSyncService, Task<T>> action)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<RecordSyncService>());
    }

    private async Task<(PlayerProfile? Profile, List<PlayerRecord> Records)> ReadAsync(Guid userId)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        return (await context.PlayerProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.UserId == userId),
            await context.PlayerRecords.AsNoTracking().Where(x => x.UserId == userId).ToListAsync());
    }

    [Fact]
    public async Task PullPersistsProfileAndRecords()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        factory.Upstream.DivingFish.Next = FakeSnapshots.With("保存玩家",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic),
            FakeSnapshots.Record(201, ChartType.DX, Difficulty.Master, "99.25"));

        SyncResult result = await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        Assert.Equal(SyncOutcome.Synced, result.Outcome);
        Assert.Equal(2, result.RecordCount);
        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.NotNull(profile);
        Assert.Equal("保存玩家", profile.Name);
        Assert.Equal(15500, profile.DXRating);
        Assert.Equal(ProberType.DivingFish, profile.Provider);
        Assert.NotNull(profile.CapturedAt);
        Assert.Equal(2, records.Count);

        PlayerRecord dx = Assert.Single(records, x => x.SongType == ChartType.DX);
        Assert.Equal(201, dx.SongId);
        Assert.Equal(Difficulty.Master, dx.Difficulty);
        Assert.Equal(320, dx.DXRating);
        CommonRecord payload = Assert.IsType<CommonRecord>(RecordPayload.Deserialize(dx.PayloadJson));
        Assert.Equal("song-201", payload.Chart.Song.Title);
        Assert.Equal(99.25m, payload.Achievements.ToDecimal());
    }

    [Fact]
    public async Task RepeatingThePullIsIdempotent()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        factory.Upstream.DivingFish.Next = FakeSnapshots.With("重复",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic),
            FakeSnapshots.Record(102, ChartType.Standard, Difficulty.Expert));

        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));
        factory.Clock.Advance(TimeSpan.FromSeconds(11));
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        (_, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Equal(2, records.Count);
        Assert.Equal(2, records.Select(x => x.Id).Distinct().Count());
    }

    [Fact]
    public async Task MissingRecordsAreRemovedByTheNextSnapshot()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns);
        FakeSource source = factory.Upstream.Lxns;
        source.Next = FakeSnapshots.With("减少",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic),
            FakeSnapshots.Record(102, ChartType.Standard, Difficulty.Expert));

        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));
        factory.Clock.Advance(TimeSpan.FromSeconds(11));
        source.Next = FakeSnapshots.With("减少", FakeSnapshots.Record(102, ChartType.Standard, Difficulty.Expert));
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        (_, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Single(records);
        Assert.Equal(102, records[0].SongId);
    }

    [Fact]
    public async Task StaleProfileRefreshesAndFreshProfileDoesNot()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns);
        FakeSource source = factory.Upstream.Lxns;
        source.Next = FakeSnapshots.With("旧名");
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        await InScopeAsync(sync => sync.EnsureProfileFreshAsync(user.Id));
        Assert.Equal(1, source.Calls);

        factory.Clock.Advance(TimeSpan.FromMinutes(11));
        source.Next = FakeSnapshots.With("新名");
        PlayerProfile? refreshed = await InScopeAsync(sync => sync.EnsureProfileFreshAsync(user.Id));

        Assert.Equal(2, source.Calls);
        Assert.Equal("新名", refreshed?.Name);
    }

    [Fact]
    public async Task ConcurrentTriggersCollapseIntoOnePull()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        FakeSource source = factory.Upstream.DivingFish;
        source.Next = FakeSnapshots.With("并发");
        source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        Task<SyncResult> first = InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));
        await source.Entered;
        Task<SyncResult> second = InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, false));
        source.Gate.SetResult();

        SyncResult[] results = await Task.WhenAll(first, second);
        Assert.Equal(1, source.Calls);
        Assert.Contains(results, x => x.Outcome == SyncOutcome.Synced);
        Assert.Contains(results, x => x.Outcome == SyncOutcome.Debounced);
    }

    [Fact]
    public async Task UnauthorizedKeepsTheSnapshotAndMarksReexchange()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        FakeSource source = factory.Upstream.DivingFish;
        source.Next = FakeSnapshots.With("保留", FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        factory.Clock.Advance(TimeSpan.FromSeconds(11));
        source.FailNext = new DfApiException(DfErrorKind.Unauthorized, "token dead",
            System.Net.HttpStatusCode.Unauthorized);
        SyncResult failed = await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        Assert.Equal(SyncOutcome.Failed, failed.Outcome);
        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Equal("保留", profile?.Name);
        Assert.NotNull(profile?.CapturedAt);
        Assert.Single(records);
        Assert.Contains("UPSTREAM_ERROR", profile?.LastError);
        Assert.Contains("unauthorized", profile?.LastError);

        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        ProviderLink link = await context.ProviderLinks.SingleAsync(x => x.UserId == user.Id);
        Assert.Equal(ProviderLinkState.NeedsReexchange, link.State);
    }

    [Fact]
    public async Task PermissionFailureMarksNeedsPermission()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns);
        factory.Upstream.Lxns.FailNext = new LxnsApiException(LxnsApiError.PermissionDisabled, "off",
            System.Net.HttpStatusCode.Forbidden);

        SyncResult failed = await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        Assert.Equal(SyncOutcome.Failed, failed.Outcome);
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        Assert.Equal(ProviderLinkState.NeedsPermission,
            (await context.ProviderLinks.SingleAsync(x => x.UserId == user.Id)).State);
    }

    [Fact]
    public async Task RevokedOrMissingLinksAreSkipped()
    {
        factory.ResetAll();
        User revoked = await CreateLinkedUserAsync(ProberType.DivingFish, ProviderLinkState.Revoked);
        User missing = await CreateLinkedUserAsync(ProberType.Lxns);

        SyncResult result = await InScopeAsync(sync => sync.SyncProviderAsync(revoked.Id, ProberType.DivingFish, true));
        Assert.Equal(SyncOutcome.NoActiveLink, result.Outcome);
        Assert.Equal(0, factory.Upstream.DivingFish.Calls);

        SyncResult absent = await InScopeAsync(sync =>
            sync.SyncProviderAsync(missing.Id, ProberType.DivingFish, true));
        Assert.Equal(SyncOutcome.NoActiveLink, absent.Outcome);
    }

    [Fact]
    public async Task UsersKeepSeparateSnapshots()
    {
        factory.ResetAll();
        User alice = await CreateLinkedUserAsync(ProberType.Lxns);
        User bob = await CreateLinkedUserAsync(ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("alice",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));
        await InScopeAsync(sync => sync.SyncProviderAsync(alice.Id, ProberType.Lxns, true));

        factory.Upstream.Lxns.Next = FakeSnapshots.With("bob",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic),
            FakeSnapshots.Record(102, ChartType.Standard, Difficulty.Basic));
        await InScopeAsync(sync => sync.SyncProviderAsync(bob.Id, ProberType.Lxns, true));

        (PlayerProfile? aliceProfile, List<PlayerRecord> aliceRecords) = await ReadAsync(alice.Id);
        (PlayerProfile? bobProfile, List<PlayerRecord> bobRecords) = await ReadAsync(bob.Id);
        Assert.Equal("alice", aliceProfile?.Name);
        Assert.Equal("bob", bobProfile?.Name);
        Assert.Single(aliceRecords);
        Assert.Equal(2, bobRecords.Count);
    }

    [Fact]
    public async Task DivingFishWirePullPersistsThroughTheRealSession()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        RecordingHandler handler = new();
        handler.Respond(json: """
            {"username":"u","rating":15000,"additional_rating":0,"nickname":"df-handler","plate":"","records":[
              {"achievements":100.5,"fc":"ap","fs":"fs","song_id":101,"level":"13","level_index":0,
               "level_label":"Basic","title":"h1","type":"SD","ds":13,"dxScore":1400,"ra":320,"rate":"sss","cid":1},
              {"achievements":99.25,"fc":"fc","fs":"sync","song_id":201,"level":"14","level_index":3,
               "level_label":"Master","title":"h2","type":"DX","ds":14,"dxScore":1300,"ra":300,"rate":"ss","cid":2}
            ]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;

        SyncResult result = await InScopeAsync(sync =>
            sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        Assert.True(result.Outcome == SyncOutcome.Synced, result.Error);
        Assert.Equal(2, result.RecordCount);
        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Equal("df-handler", profile?.Name);
        Assert.Equal(2, records.Count);
        Assert.All(handler.Requests, request =>
        {
            Assert.Equal("/api/maimaidxprober/player/records", request.Path);
            Assert.StartsWith("Bearer df-", request.Authorization);
        });
    }

    [Fact]
    public async Task LxnsWirePullPersistsThroughTheRealSession()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns);
        RecordingHandler handler = new();
        handler.Respond(json: """
            {"success":true,"code":200,"data":
              {"name":"lx-handler","rating":14000,"friend_code":123,"course_rank":20,"class_rank":20,"star":0}}
            """);
        handler.Respond(json: """
            {"success":true,"code":200,"data":[
              {"id":101,"song_name":"h1","level":"13","level_index":0,"type":"standard",
               "achievements":100.5,"dx_score":1400,"dx_star":4,"dx_rating":320,"rate":"sss","fc":"ap","fs":"fs"}]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;

        SyncResult result = await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        Assert.True(result.Outcome == SyncOutcome.Synced, result.Error);
        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Equal("lx-handler", profile?.Name);
        PlayerRecord record = Assert.Single(records);
        Assert.Equal(101, record.SongId);
        Assert.Equal(
            ["/api/v0/user/maimai/player", "/api/v0/user/maimai/player/scores"],
            handler.Requests.Select(x => x.Path));
    }

    [Fact]
    public async Task RepeatingAHandlerPullIsIdempotent()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.DivingFish);
        RecordingHandler handler = new();
        string json = """
            {"username":"u","rating":1,"additional_rating":0,"nickname":"idem","plate":"","records":[
              {"achievements":100.5,"fc":"ap","fs":"fs","song_id":101,"level":"13","level_index":0,
               "level_label":"Basic","title":"h1","type":"SD","ds":13,"dxScore":1400,"ra":320,"rate":"sss","cid":1}
            ]}
            """;
        handler.Respond(json: json);
        handler.Respond(json: json);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;

        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));
        factory.Clock.Advance(TimeSpan.FromSeconds(11));
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.DivingFish, true));

        (_, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Single(records);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task PersonalKeyPullRetriesOnceAfterATimeout()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns, personalKey: "key-1");
        RecordingHandler handler = new();
        handler.DelayThenRespond(TimeSpan.FromMilliseconds(400));
        handler.Respond(json: """
            {"success":true,"code":200,"data":
              {"name":"personal","rating":14000,"friend_code":123,"course_rank":20,"class_rank":20,"star":0}}
            """);
        handler.Respond(json: """
            {"success":true,"code":200,"data":[
              {"id":101,"song_name":"h1","level":"13","level_index":0,"type":"standard",
               "achievements":100.5,"dx_score":1400,"dx_star":4,"dx_rating":320,"rate":"sss","fc":"ap","fs":"fs"}]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;
        factory.Sources.Timeout = TimeSpan.FromMilliseconds(100);

        SyncResult result = await InScopeAsync(sync =>
            sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        Assert.Equal(SyncOutcome.Synced, result.Outcome);
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("key-1", request.UserToken));
    }

    [Fact]
    public async Task PersonalKeySecondFailureKeepsTheOldSnapshot()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns, personalKey: "key-1");
        RecordingHandler handler = new();
        handler.Respond(json: """
            {"success":true,"code":200,"data":
              {"name":"personal","rating":14000,"friend_code":123,"course_rank":20,"class_rank":20,"star":0}}
            """);
        handler.Respond(json: """
            {"success":true,"code":200,"data":[
              {"id":101,"song_name":"h1","level":"13","level_index":0,"type":"standard",
               "achievements":100.5,"dx_score":1400,"dx_star":4,"dx_rating":320,"rate":"sss","fc":"ap","fs":"fs"}]}
            """);
        factory.Sources.Wire = true;
        factory.Sources.Handler = handler;
        await InScopeAsync(sync => sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        handler.Reset();
        handler.Respond(System.Net.HttpStatusCode.InternalServerError, """{"success":false,"code":500}""");
        handler.Respond(System.Net.HttpStatusCode.InternalServerError, """{"success":false,"code":500}""");
        SyncResult failed = await InScopeAsync(sync =>
            sync.SyncProviderAsync(user.Id, ProberType.Lxns, true));

        Assert.Equal(SyncOutcome.Failed, failed.Outcome);
        Assert.Contains("UPSTREAM_ERROR", failed.Error);
        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.Contains("UPSTREAM_ERROR", profile?.LastError);
        Assert.Single(records);
        Assert.Equal(101, records[0].SongId);
    }

    private static async Task<JsonElement> CallAsync(HttpClient client, string method, object? parameters, int id)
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
            body = body.Split('\n')
                .Where(x => x.StartsWith("data: ", StringComparison.Ordinal))
                .Select(x => x["data: ".Length..])
                .LastOrDefault() ?? body;
        }

        using JsonDocument document = JsonDocument.Parse(body);
        return document.RootElement.Clone();
    }

    private static async Task<JsonElement> CallToolAsync(HttpClient client, string name, object arguments)
    {
        JsonElement initialize = await CallAsync(client, "initialize", new
        {
            protocolVersion = "2025-11-25",
            capabilities = new { },
            clientInfo = new { name = "tests", version = "1" },
        }, id: 1);
        Assert.True(initialize.TryGetProperty("result", out _));
        return await CallAsync(client, "tools/call", new { name, arguments }, id: 2);
    }

    private static string Text(JsonElement result) =>
        result.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString() ?? "";

    [Fact]
    public async Task McpTriggerSyncPullsAndReportsTheOutcome()
    {
        factory.ResetAll();
        User user = await CreateLinkedUserAsync(ProberType.Lxns);
        factory.Upstream.Lxns.Next = FakeSnapshots.With("mcp",
            FakeSnapshots.Record(101, ChartType.Standard, Difficulty.Basic));

        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage issued = await client.PostAsync("/api/personal-token",
            new FormUrlEncodedContent([]));
        using JsonDocument tokenDocument = JsonDocument.Parse(await issued.Content.ReadAsStringAsync());
        string token = tokenDocument.RootElement.GetProperty("token").GetString()!;
        client.DefaultRequestHeaders.Remove("X-Kuma-User");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        JsonElement synced = await CallToolAsync(client, "trigger_sync", new { provider = "lxns" });
        string syncedText = Text(synced);
        Assert.Contains("Synced", syncedText);
        Assert.Contains("\"records\":1", syncedText);

        (PlayerProfile? profile, List<PlayerRecord> records) = await ReadAsync(user.Id);
        Assert.NotNull(profile?.CapturedAt);
        Assert.Single(records);

        JsonElement debounced = await CallToolAsync(client, "trigger_sync", new { provider = "lxns" });
        Assert.Contains("Debounced", Text(debounced));
        Assert.Equal(1, factory.Upstream.Lxns.Calls);
    }
}
