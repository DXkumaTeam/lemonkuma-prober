using Lemonkuma.Prober.Common;
using System.Collections.Concurrent;

namespace Lemonkuma.Prober.Sync;

/// <summary>
/// In-process gates per user and provider so concurrent triggers share one upstream pull. Process
/// local like the binding sessions; a second instance could still race, which the unique index and
/// idempotent upsert absorb.
/// </summary>
public sealed class SyncLocks
{
    private readonly ConcurrentDictionary<(Guid UserId, ProberType Provider), SemaphoreSlim> _gates = new();

    public async Task<IDisposable> AcquireAsync(Guid userId, ProberType provider,
        CancellationToken cancellationToken = default)
    {
        SemaphoreSlim gate = _gates.GetOrAdd((userId, provider), _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
