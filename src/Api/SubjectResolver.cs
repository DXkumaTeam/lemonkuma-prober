using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using EState = Lemonkuma.Prober.Persistence.ProviderLinkState;

namespace Lemonkuma.Prober.Api;

/// <summary>
/// A <c>{subject_ref}</c> resolved against the calling app's authorizations. <see cref="MayMasked"/>
/// tells the bot that this is a cross-user view; <see cref="IsMasked"/> means the target's upstream
/// consent currently hides the data, so endpoints should answer <c>MASKED</c>.
/// </summary>
public sealed record ResolvedSubject(Guid UserId, bool IsSelf, bool MayMasked, bool IsMasked);

/// <summary>
/// Resolves <c>ref:</c> subjects only inside the caller's own app, so a ref leaked from another app
/// answers 404. Personal-token callers hold no app, so their refs must belong to themselves.
/// </summary>
public sealed class SubjectResolver(ProberDbContext context)
{
    public async Task<ResolvedSubject> ResolveAsync(AccessTokenInfo caller, string subjectRef,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(subjectRef))
        {
            throw ApiErrors.NotFound("Missing subject ref.");
        }

        IQueryable<PersistenceAuthorization> query = context.Authorizations.AsNoTracking()
            .Where(x => x.SubjectRef == subjectRef && x.RevokedAt == null);
        query = caller.App is null
            ? query.Where(x => x.UserId == caller.User.Id)
            : query.Where(x => x.AppId == caller.App.Id);

        PersistenceAuthorization? authorization = await query.FirstOrDefaultAsync(cancellationToken);
        if (authorization is null)
        {
            throw ApiErrors.NotFound("No subject is bound to this ref for the calling app.");
        }

        if (authorization.UserId == caller.User.Id)
        {
            return new(authorization.UserId, true, false, false);
        }

        bool masked = await context.ProviderLinks.AsNoTracking().AnyAsync(
            x => x.UserId == authorization.UserId && x.State == EState.NeedsPermission, cancellationToken);
        return new(authorization.UserId, false, true, masked);
    }
}

public static class Masking
{
    /// <summary>Throws <c>MASKED</c> when the resolved target has hidden its data from others.</summary>
    public static void EnsureVisible(ResolvedSubject subject)
    {
        if (subject.IsMasked)
        {
            throw ApiErrors.Masked(details: new { may_masked = subject.MayMasked });
        }
    }

    /// <summary>Copies the cross-user hint onto a common user before serialising it.</summary>
    public static void Apply(Common.User user, ResolvedSubject subject)
    {
        user.MayMasked = subject.MayMasked;
    }
}
