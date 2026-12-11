using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;
using EState = Lemonkuma.Prober.Persistence.ProviderLinkState;
using CommonRecord = Lemonkuma.Prober.Common.Record;

namespace Lemonkuma.Prober.Sync;

public enum SyncOutcome
{
    Synced,
    Debounced,
    NoActiveLink,
    Failed,
}

public sealed record SyncResult(Guid UserId, ProberType Provider, SyncOutcome Outcome, int RecordCount,
    DateTimeOffset? CapturedAt, string? Error);

/// <summary>
/// Pulls a player snapshot from the active upstream link and replaces the stored profile and record
/// set in one save. Repeated triggers inside <see cref="Debounce"/> reuse the last attempt; profile
/// endpoints may refresh after <see cref="ProfileFreshness"/>, while a full record pull is explicit.
/// </summary>
public sealed class RecordSyncService(ProberDbContext context, ProviderSnapshotSourceFactory sources,
    SyncLocks locks, TimeProvider time)
{
    public static readonly TimeSpan Debounce = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ProfileFreshness = TimeSpan.FromMinutes(10);

    private sealed record Failure(string Detail, EState? LinkState);

    public async Task<PlayerProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await context.PlayerProfiles.AsNoTracking()
            .SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken);

    public async Task<List<PlayerRecord>> GetRecordsAsync(Guid userId,
        CancellationToken cancellationToken = default) =>
        await context.PlayerRecords.AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.SongId).ThenBy(x => x.SongType).ThenBy(x => x.Difficulty)
            .ToListAsync(cancellationToken);

    /// <summary>Returns the profile, refreshing it first when the snapshot is older than the horizon.</summary>
    public async Task<PlayerProfile?> EnsureProfileFreshAsync(Guid userId,
        CancellationToken cancellationToken = default)
    {
        PlayerProfile? profile = await GetProfileAsync(userId, cancellationToken);
        if (profile?.CapturedAt is { } captured && captured > time.GetUtcNow() - ProfileFreshness)
        {
            return profile;
        }

        ELink? link = (await context.ProviderLinks
                .Where(x => x.UserId == userId && x.State == EState.Active)
                .ToListAsync(cancellationToken))
            .OrderByDescending(x => x.CreatedAt)
            .FirstOrDefault();
        if (link is null)
        {
            return profile;
        }

        await SyncProviderAsync(userId, link.Provider, force: false, cancellationToken);
        return await GetProfileAsync(userId, cancellationToken);
    }

    /// <summary>Fans out to every active link, or just <paramref name="provider"/> when given.</summary>
    public async Task<List<SyncResult>> TriggerAsync(Guid userId, ProberType? provider,
        CancellationToken cancellationToken = default)
    {
        List<ProberType> providers;
        if (provider is { } only)
        {
            providers = [only];
        }
        else
        {
            providers = await context.ProviderLinks
                .Where(x => x.UserId == userId && x.State == EState.Active)
                .Select(x => x.Provider)
                .ToListAsync(cancellationToken);
        }

        List<SyncResult> results = [];
        foreach (ProberType kind in providers)
        {
            results.Add(await SyncProviderAsync(userId, kind, force: false, cancellationToken));
        }

        return results;
    }

    public async Task<SyncResult> SyncProviderAsync(Guid userId, ProberType provider, bool force,
        CancellationToken cancellationToken = default)
    {
        ELink? link = await context.ProviderLinks
            .SingleOrDefaultAsync(x => x.UserId == userId && x.Provider == provider, cancellationToken);
        if (link is null || link.State == EState.Revoked)
        {
            return new(userId, provider, SyncOutcome.NoActiveLink, 0, null, null);
        }

        PlayerProfile? seen = await GetProfileAsync(userId, cancellationToken);
        if (!force && IsRecent(seen))
        {
            return Debounced(userId, provider, seen);
        }

        using IDisposable lease = await locks.AcquireAsync(userId, provider, cancellationToken);

        // Waiting may have let another trigger finish; only then count it as debounced.
        seen = await GetProfileAsync(userId, cancellationToken);
        if (!force && IsRecent(seen))
        {
            return Debounced(userId, provider, seen);
        }

        DateTimeOffset now = time.GetUtcNow();
        PlayerProfile profile = await context.PlayerProfiles
            .SingleOrDefaultAsync(x => x.UserId == userId, cancellationToken) ?? AddProfile(userId);
        profile.AttemptedAt = now;

        int existingCount = await context.PlayerRecords.CountAsync(x => x.UserId == userId, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);

        PlayerSnapshot snapshot;
        try
        {
            snapshot = await sources.Create(link).FetchAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The caller went away; an upstream timeout is recorded like any other failure instead.
            throw;
        }
        catch (Exception exception)
        {
            Failure failure = Classify(exception);
            profile.LastError = failure.Detail;
            profile.LastErrorAt = now;
            if (failure.LinkState is { } state)
            {
                link.State = state;
            }

            await context.SaveChangesAsync(cancellationToken);
            return new(userId, provider, SyncOutcome.Failed, existingCount, profile.CapturedAt,
                profile.LastError);
        }

        PlayerProfileValues.Apply(profile, snapshot.Profile, provider);
        await ReplaceRecordsAsync(userId, snapshot.Records, now, cancellationToken);

        if (link.State is EState.NeedsReexchange or EState.NeedsPermission)
        {
            link.State = EState.Active;
        }

        profile.CapturedAt = now;
        profile.LastError = null;
        profile.LastErrorAt = null;
        await context.SaveChangesAsync(cancellationToken);

        return new(userId, provider, SyncOutcome.Synced, snapshot.Records.Count, profile.CapturedAt, null);
    }

    private bool IsRecent(PlayerProfile? profile) =>
        profile?.AttemptedAt is { } attempted && attempted > time.GetUtcNow() - Debounce;

    private PlayerProfile AddProfile(Guid userId)
    {
        PlayerProfile profile = new() { UserId = userId };
        context.PlayerProfiles.Add(profile);
        return profile;
    }

    private static SyncResult Debounced(Guid userId, ProberType provider, PlayerProfile? profile) =>
        new(userId, provider, SyncOutcome.Debounced, 0, profile?.CapturedAt, profile?.LastError);

    private async Task ReplaceRecordsAsync(Guid userId, IReadOnlyList<CommonRecord> incoming,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        List<PlayerRecord> existing = await context.PlayerRecords
            .Where(x => x.UserId == userId)
            .ToListAsync(cancellationToken);
        Dictionary<(int SongId, ChartType Type, Difficulty Difficulty), PlayerRecord> byKey =
            existing.ToDictionary(x => (x.SongId, x.SongType, x.Difficulty));
        HashSet<(int SongId, ChartType Type, Difficulty Difficulty)> seen = [];

        foreach (CommonRecord record in incoming)
        {
            Chart chart = record.Chart;
            (int SongId, ChartType Type, Difficulty Difficulty) key =
                (chart.Song.Id, chart.Song.Type, chart.Difficulty);
            if (!seen.Add(key))
            {
                continue;
            }

            if (!byKey.TryGetValue(key, out PlayerRecord? row))
            {
                row = new PlayerRecord { UserId = userId, SongId = key.SongId, SongType = key.Type, Difficulty = key.Difficulty };
                context.PlayerRecords.Add(row);
            }

            row.ComboFlag = record.ComboFlag;
            row.SyncFlag = record.SyncFlag;
            row.Rank = record.Rank;
            row.Achievements = record.Achievements.ToDecimal();
            row.DXScore = record.DXScore;
            row.DXScoreRank = record.DXScoreRank;
            row.DXRating = record.DXRating;
            row.PayloadJson = RecordPayload.Serialize(record);
            row.CapturedAt = now;
        }

        foreach ((var key, PlayerRecord row) in byKey)
        {
            if (!seen.Contains(key))
            {
                context.PlayerRecords.Remove(row);
            }
        }
    }

    private static Failure Classify(Exception exception) => exception switch
    {
        ProviderDisabledException disabled =>
            new("UPSTREAM_ERROR: provider disabled" + (disabled.Reason is null ? "" : $": {disabled.Reason}"), null),
        DfApiException { Kind: DfErrorKind.Unauthorized } =>
            new("UPSTREAM_ERROR: divingfish unauthorized", EState.NeedsReexchange),
        DfApiException { Kind: DfErrorKind.UserGone } =>
            new("UPSTREAM_ERROR: divingfish user gone", EState.NeedsReexchange),
        DfApiException { Kind: DfErrorKind.ScopeMissing or DfErrorKind.AgreementRequired or DfErrorKind.Forbidden } =>
            new($"UPSTREAM_ERROR: divingfish {exception.Message}", EState.NeedsPermission),
        DfApiException divingFish =>
            new($"UPSTREAM_ERROR: divingfish {divingFish.Kind}", null),
        LxnsApiException { Kind: LxnsApiError.Unauthorized } =>
            new("UPSTREAM_ERROR: lxns unauthorized", EState.NeedsReexchange),
        LxnsApiException { Kind: LxnsApiError.Forbidden or LxnsApiError.PermissionDisabled } =>
            new($"UPSTREAM_ERROR: lxns {exception.Message}", EState.NeedsPermission),
        LxnsApiException lxns =>
            new($"UPSTREAM_ERROR: lxns {lxns.Kind}", null),
        _ => new($"UPSTREAM_ERROR: {exception.GetType().Name}: {exception.Message}", null),
    };
}

/// <summary>Copies normalised profile values onto the snapshot row, trimming column limits.</summary>
internal static class PlayerProfileValues
{
    public static void Apply(PlayerProfile profile, Common.User user, ProberType provider)
    {
        profile.Provider = provider;
        profile.Name = Trim(user.Name, 64);
        profile.DXRating = user.DXRating;
        profile.GradeRank = user.GradeRank;
        profile.ClassRank = user.ClassRank;
        profile.TitleColor = user.TitleColor;
        profile.Title = Trim(user.Title, 128);
        profile.IconId = user.IconId;
        profile.PlateId = user.PlateId;
        profile.FrameId = user.FrameId;
    }

    private static string Trim(string value, int max) =>
        value.Length <= max ? value : value[..max];
}
