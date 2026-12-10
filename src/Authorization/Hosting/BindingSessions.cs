using Lemonkuma.Prober.Common;

namespace Lemonkuma.Prober.Authorization.Hosting;

public sealed record PendingBinding(Guid UserId, ProberType Provider, BindingStart Binding, DateTimeOffset ExpiresAt);

/// <summary>Holds bindings between "start" and the callback or the first completed poll.</summary>
public sealed class BindingSessions(TimeProvider time)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly Dictionary<string, PendingBinding> _pending = new(StringComparer.Ordinal);

    public string Put(Guid userId, ProberType provider, BindingStart binding)
    {
        Prune();
        string key = binding.State ?? binding.DeviceCode
            ?? throw new ArgumentException("Binding has neither state nor device code.", nameof(binding));
        _pending[key] = new(userId, provider, binding, time.GetUtcNow() + Lifetime);
        return key;
    }

    public PendingBinding? Take(string? key)
    {
        if (string.IsNullOrEmpty(key) || !_pending.Remove(key, out PendingBinding? pending))
        {
            return null;
        }

        return pending.ExpiresAt > time.GetUtcNow() ? pending : null;
    }

    private void Prune()
    {
        DateTimeOffset now = time.GetUtcNow();
        foreach (string expired in _pending.Where(x => x.Value.ExpiresAt <= now).Select(x => x.Key).ToList())
        {
            _pending.Remove(expired);
        }
    }
}
