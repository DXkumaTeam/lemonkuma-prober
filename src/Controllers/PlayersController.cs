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
