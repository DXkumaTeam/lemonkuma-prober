using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Lemonkuma.Prober.Authorization.Server;

public enum QuotaWindow
{
    Day,
    Hour,
}

/// <summary>
/// Enforces the ADR-0006 allowances with atomic increments. A minute counts at most once per
/// key, so a retried request inside the same minute is free.
/// </summary>
public sealed class QuotaService(ProberDbContext context, TimeProvider time, IOptions<OAuthOptions> options)
{
    public async Task ConsumeDataAsync(App app, Guid userId, CancellationToken cancellationToken = default)
    {
        OAuthOptions limits = options.Value;
        if (!await TryConsumeAsync(app.Id, userId, QuotaKind.DataUser, QuotaWindow.Day,
                limits.DataCallsPerUserPerDay, cancellationToken))
        {
            throw Exceeded("The per-user daily allowance is exhausted.");
        }

        int users = await context.Authorizations
            .CountAsync(x => x.AppId == app.Id && x.RevokedAt == null, cancellationToken);
        int appLimit = limits.DataCallsPerAppPerDayBase + (limits.DataCallsPerAppPerDayPerUser * users);

        if (!await TryConsumeAsync(app.Id, null, QuotaKind.DataApp, QuotaWindow.Day, appLimit, cancellationToken))
        {
            throw Exceeded("The app's daily allowance is exhausted.");
        }
    }

    public async Task ConsumeExchangeAsync(App app, Guid userId, CancellationToken cancellationToken = default)
    {
        OAuthOptions limits = options.Value;
        if (!await TryConsumeAsync(app.Id, userId, QuotaKind.ExchangeUser, QuotaWindow.Hour,
                limits.ExchangesPerUserPerHour, cancellationToken))
        {
            throw new OAuthException(System.Net.HttpStatusCode.TooManyRequests, OAuthError.SlowDown,
                "The per-user hourly exchange allowance is exhausted.");
        }

        if (!await TryConsumeAsync(app.Id, null, QuotaKind.ExchangeApp, QuotaWindow.Hour,
                limits.ExchangesPerAppPerHour, cancellationToken))
        {
            throw new OAuthException(System.Net.HttpStatusCode.TooManyRequests, OAuthError.SlowDown,
                "The app's hourly exchange allowance is exhausted.");
        }
    }

    private async Task<bool> TryConsumeAsync(Guid appId, Guid? userId, QuotaKind kind, QuotaWindow window,
        int limit, CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        DateTimeOffset start = window == QuotaWindow.Day ? StartOfDay(now) : StartOfHour(now);
        DateTimeOffset minute = StartOfMinute(now);

        QuotaCounter? current = await context.QuotaCounters.AsNoTracking()
            .SingleOrDefaultAsync(x => x.AppId == appId && x.UserId == userId && x.Kind == kind &&
                x.WindowStart == start, cancellationToken);

        // A rejected call should not consume anything; a repeat within the same minute is free.
        if (current is not null && current.LastMinute != minute && current.Count >= limit)
        {
            return false;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            int affected = await UpdateAsync(appId, userId, kind, start, minute, cancellationToken);
            if (affected == 1)
            {
                break;
            }

            if (attempt == 1)
            {
                return true;
            }

            QuotaCounter pending = new()
            {
                AppId = appId,
                UserId = userId,
                Kind = kind,
                WindowStart = start,
                LastMinute = minute,
                Count = 1,
            };
            context.QuotaCounters.Add(pending);
            try
            {
                await context.SaveChangesAsync(cancellationToken);
                break;
            }
            catch (DbUpdateException)
            {
                // Another request inserted the row first; detach just this one and retry the update.
                context.Entry(pending).State = EntityState.Detached;
            }
        }

        int count = await context.QuotaCounters
            .Where(x => x.AppId == appId && x.UserId == userId && x.Kind == kind && x.WindowStart == start)
            .SumAsync(x => x.Count, cancellationToken);

        return count <= limit;
    }

    private Task<int> UpdateAsync(Guid appId, Guid? userId, QuotaKind kind, DateTimeOffset start,
        DateTimeOffset minute, CancellationToken cancellationToken) =>
        context.QuotaCounters
            .Where(x => x.AppId == appId && x.UserId == userId && x.Kind == kind && x.WindowStart == start)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(x => x.Count, x => x.LastMinute == minute ? x.Count : x.Count + 1)
                .SetProperty(x => x.LastMinute, _ => minute), cancellationToken);

    private static OAuthException Exceeded(string description) =>
        new(System.Net.HttpStatusCode.TooManyRequests, "quota_exceeded", description);

    private static DateTimeOffset StartOfDay(DateTimeOffset value) =>
        new(value.UtcDateTime.Date, TimeSpan.Zero);

    private static DateTimeOffset StartOfHour(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        return new(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerHour)), TimeSpan.Zero);
    }

    private static DateTimeOffset StartOfMinute(DateTimeOffset value)
    {
        DateTime utc = value.UtcDateTime;
        return new(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMinute)), TimeSpan.Zero);
    }
}
