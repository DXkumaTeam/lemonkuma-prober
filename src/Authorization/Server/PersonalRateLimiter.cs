using Microsoft.Extensions.Options;
using System.Collections.Concurrent;

namespace Lemonkuma.Prober.Authorization.Server;

/// <summary>Fixed-minute allowance for personal tokens, which have no app quota.</summary>
public sealed class PersonalRateLimiter(IOptions<OAuthOptions> options, TimeProvider time)
{
    private readonly ConcurrentDictionary<Guid, (DateTimeOffset Minute, int Count)> _minute = new();

    public bool TryAcquire(Guid userId)
    {
        DateTime utc = time.GetUtcNow().UtcDateTime;
        DateTimeOffset minute = new(utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMinute)), TimeSpan.Zero);
        int limit = options.Value.PersonalTokenCallsPerMinute;

        (DateTimeOffset Minute, int Count) result = _minute.AddOrUpdate(userId,
            _ => (minute, 1),
            (_, current) => current.Minute == minute ? (minute, current.Count + 1) : (minute, 1));

        return result.Count <= limit;
    }
}
