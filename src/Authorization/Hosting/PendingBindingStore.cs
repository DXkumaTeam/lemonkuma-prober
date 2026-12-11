using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace Lemonkuma.Prober.Authorization.Hosting;

public sealed record PendingBinding(Guid UserId, ProberType Provider, BindingStart Binding, DateTimeOffset ExpiresAt);

/// <summary>
/// Holds bindings between "start" and the callback or the first completed poll. Rows live in the
/// database with an encrypted payload so a restart (or another instance) can finish the flow.
/// </summary>
public sealed class PendingBindingStore(ProberDbContext context, SecretProtector protector, TimeProvider time)
{
    private static readonly TimeSpan s_lifetime = TimeSpan.FromMinutes(15);

    public async Task<string> PutAsync(Guid userId, ProberType provider, BindingStart binding,
        CancellationToken cancellationToken = default)
    {
        await PruneAsync(cancellationToken);
        string key = binding.State ?? binding.DeviceCode
            ?? throw new ArgumentException("Binding has neither state nor device code.", nameof(binding));
        PendingBinding pending = new(userId, provider, binding, time.GetUtcNow() + s_lifetime);

        PendingBindingRow? row = await context.PendingBindings.FindAsync([key], cancellationToken);
        if (row is null)
        {
            row = new() { Key = key };
            context.PendingBindings.Add(row);
        }

        row.Provider = provider;
        row.Payload = protector.Protect(JsonSerializer.Serialize(pending));
        row.ExpiresAt = pending.ExpiresAt;
        await context.SaveChangesAsync(cancellationToken);
        return key;
    }

    /// <summary>Consumes the binding; an expired row is removed and reported as missing.</summary>
    public async Task<PendingBinding?> TakeAsync(string? key, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        PendingBindingRow? row = await context.PendingBindings.FindAsync([key], cancellationToken);
        if (row is null)
        {
            return null;
        }

        context.PendingBindings.Remove(row);
        await context.SaveChangesAsync(cancellationToken);

        return row.ExpiresAt > time.GetUtcNow()
            ? JsonSerializer.Deserialize<PendingBinding>(protector.Unprotect(row.Payload))
            : null;
    }

    private async Task PruneAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset now = time.GetUtcNow();
        // SQLite cannot translate a DateTimeOffset comparison, so filter the keys client-side.
        List<string> expired = (await context.PendingBindings.AsNoTracking()
                .Select(x => new { x.Key, x.ExpiresAt })
                .ToListAsync(cancellationToken))
            .Where(x => x.ExpiresAt <= now)
            .Select(x => x.Key)
            .ToList();
        if (expired.Count > 0)
        {
            await context.PendingBindings.Where(x => expired.Contains(x.Key))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
