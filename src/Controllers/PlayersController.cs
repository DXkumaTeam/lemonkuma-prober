using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Lemonkuma.Prober.Sync;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using CommonRecord = Lemonkuma.Prober.Common.Record;
using CommonUser = Lemonkuma.Prober.Common.User;

namespace Lemonkuma.Prober.Controllers;

/// <summary>Player profile snapshots and best scores; the caller always comes from the token.</summary>
[ApiController]
public sealed class PlayersController(ProberDbContext context, RecordSyncService sync,
    SubjectResolver subjects) : ControllerBase
{
    private const int BestLimit = 50;
    private const int RecordsPageSize = 50;
    private const int RecordsAllLimit = 10_000;

    [HttpGet("/players/me")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        return await ProfileAsync(caller.User.Id, null, cancellationToken);
    }

    [HttpGet("/players/{subjectRef}/profile")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<IActionResult> Profile(string subjectRef, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject subject = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return await ProfileAsync(subject.UserId, subject, cancellationToken);
    }

    [HttpGet("/players/me/bests")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> MyBests(CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        return await BestsAsync(caller.User.Id, null, cancellationToken);
    }

    [HttpGet("/players/{subjectRef}/bests")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> Bests(string subjectRef, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject subject = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return await BestsAsync(subject.UserId, subject, cancellationToken);
    }

    [HttpGet("/players/me/records")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> MyRecords(string? page, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        return await RecordsAsync(caller.User.Id, null, PageSkip(page), RecordsPageSize, cancellationToken);
    }

    [HttpGet("/players/me/records/all")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> MyRecordsAll(CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        return await RecordsAsync(caller.User.Id, null, 0, RecordsAllLimit, cancellationToken);
    }

    [HttpGet("/players/{subjectRef}/records")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> Records(string subjectRef, string? page,
        CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject subject = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return await RecordsAsync(subject.UserId, subject, PageSkip(page), RecordsPageSize, cancellationToken);
    }

    [HttpGet("/players/{subjectRef}/records/all")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> RecordsAll(string subjectRef, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject subject = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return await RecordsAsync(subject.UserId, subject, 0, RecordsAllLimit, cancellationToken);
    }

    [HttpGet("/players/me/records/{songId}")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> MyRecord(string songId, string? song_type,
        CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        return await RecordAsync(caller.User.Id, null, songId, song_type, cancellationToken);
    }

    [HttpGet("/players/{subjectRef}/records/{songId}")]
    [RequireScope(Scope.RecordsRead)]
    public async Task<IActionResult> Record(string subjectRef, string songId, string? song_type,
        CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject subject = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return await RecordAsync(subject.UserId, subject, songId, song_type, cancellationToken);
    }

    private async Task<IActionResult> ProfileAsync(Guid userId, ResolvedSubject? subject,
        CancellationToken cancellationToken)
    {
        if (subject is { } resolved)
        {
            Masking.EnsureVisible(resolved);
        }

        PlayerProfile? profile = await sync.EnsureProfileFreshAsync(userId, cancellationToken);
        if (profile?.CapturedAt is null)
        {
            throw Missing(profile);
        }

        CommonUser user = ToCommon(profile);
        if (subject is { } masked)
        {
            Masking.Apply(user, masked);
        }

        return new JsonResult(user);
    }

    private async Task<IActionResult> BestsAsync(Guid userId, ResolvedSubject? subject,
        CancellationToken cancellationToken)
    {
        if (subject is { } resolved)
        {
            Masking.EnsureVisible(resolved);
        }

        PlayerProfile? profile = await sync.EnsureProfileFreshAsync(userId, cancellationToken);
        if (profile?.CapturedAt is null)
        {
            throw Missing(profile);
        }

        List<PlayerRecord> rows = await context.PlayerRecords.AsNoTracking()
            .Where(x => x.UserId == userId)
            .ToListAsync(cancellationToken);
        List<CommonRecord> bests = rows
            .OrderByDescending(x => x.DXRating)
            .ThenByDescending(x => x.Achievements)
            .Take(BestLimit)
            .Select(x => RecordPayload.Deserialize(x.PayloadJson))
            .OfType<CommonRecord>()
            .ToList();

        return new JsonResult(bests);
    }

    private async Task<IActionResult> RecordsAsync(Guid userId, ResolvedSubject? subject, int skip, int take,
        CancellationToken cancellationToken)
    {
        if (subject is { } resolved)
        {
            Masking.EnsureVisible(resolved);
        }

        PlayerProfile? profile = await sync.EnsureProfileFreshAsync(userId, cancellationToken);
        if (profile?.CapturedAt is null)
        {
            throw Missing(profile);
        }

        List<PlayerRecord> rows = await context.PlayerRecords.AsNoTracking()
            .Where(x => x.UserId == userId)
            .OrderBy(x => x.SongId).ThenBy(x => x.SongType).ThenBy(x => x.Difficulty)
            .Skip(skip).Take(take)
            .ToListAsync(cancellationToken);

        return new JsonResult(rows
            .Select(x => RecordPayload.Deserialize(x.PayloadJson))
            .OfType<CommonRecord>()
            .ToList());
    }

    /// <summary>One-based pages; out-of-range pages return an empty array.</summary>
    private static int PageSkip(string? page)
    {
        if (string.IsNullOrEmpty(page))
        {
            return 0;
        }

        if (!int.TryParse(page, out int value) || value < 1)
        {
            throw ApiErrors.InvalidArgument("page must be a positive integer.");
        }

        long skip = (long)(value - 1) * RecordsPageSize;
        return (int)Math.Min(skip, int.MaxValue);
    }

    private async Task<IActionResult> RecordAsync(Guid userId, ResolvedSubject? subject, string songId,
        string? songType, CancellationToken cancellationToken)
    {
        if (!int.TryParse(songId, out int id) || id < 0)
        {
            throw ApiErrors.InvalidArgument("songId must be a non-negative integer.");
        }

        ChartType? type = ParseSongType(songType);

        if (subject is { } resolved)
        {
            Masking.EnsureVisible(resolved);
        }

        PlayerProfile? profile = await sync.EnsureProfileFreshAsync(userId, cancellationToken);
        if (profile?.CapturedAt is null)
        {
            throw Missing(profile);
        }

        IQueryable<PlayerRecord> query = context.PlayerRecords.AsNoTracking()
            .Where(x => x.UserId == userId && x.SongId == id);
        if (type is { } wanted)
        {
            query = query.Where(x => x.SongType == wanted);
        }

        List<PlayerRecord> rows = await query.Take(2).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            throw ApiErrors.NotFound($"No record for song {id}.");
        }

        if (rows.Count > 1)
        {
            throw ApiErrors.AmbiguousSong(new
            {
                song_id = id,
                options = rows.Select(x => SongTypeWire(x.SongType)).Distinct().Order(),
            });
        }

        return new JsonResult(RecordPayload.Deserialize(rows[0].PayloadJson));
    }

    private static ChartType? ParseSongType(string? value) => value?.ToLowerInvariant() switch
    {
        null or "" => null,
        "standard" or "sd" => ChartType.Standard,
        "dx" => ChartType.DX,
        "utage" => ChartType.Utage,
        _ => throw ApiErrors.InvalidArgument("song_type must be standard, dx or utage."),
    };

    private static string SongTypeWire(ChartType type) => type switch
    {
        ChartType.Standard => "standard",
        ChartType.DX => "dx",
        _ => "utage",
    };

    private static ApiErrorException Missing(PlayerProfile? profile) =>
        profile?.LastError is { } error
            ? ApiErrors.UpstreamError(error)
            : ApiErrors.NotFound("No profile snapshot is available.");

    private static CommonUser ToCommon(PlayerProfile profile) => new()
    {
        Prober = profile.Provider,
        Name = profile.Name,
        DXRating = profile.DXRating,
        TitleColor = profile.TitleColor,
        Title = profile.Title,
        GradeRank = profile.GradeRank,
        ClassRank = profile.ClassRank,
        IconId = profile.IconId,
        PlateId = profile.PlateId,
        FrameId = profile.FrameId,
    };
}
