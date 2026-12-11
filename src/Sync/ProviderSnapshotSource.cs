using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Models;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Persistence;
using Microsoft.Extensions.Options;
using CommonPlayer = Lemonkuma.Prober.Common.User;
using CommonRecord = Lemonkuma.Prober.Common.Record;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;
using IdentityLink = Lemonkuma.Prober.Authorization.ProviderLink;
using LxnsPlayer = Lemonkuma.Prober.Lxns.Models.Player;
using LxnsRecord = Lemonkuma.Prober.Lxns.Models.Record;

namespace Lemonkuma.Prober.Sync;

/// <summary>One upstream pull: profile plus every chart the account has a score on.</summary>
public sealed record PlayerSnapshot(CommonPlayer Profile, IReadOnlyList<CommonRecord> Records);

/// <summary>
/// A provider pull already normalised to <c>Common</c>. Tests substitute this seam so storage tests
/// do not need the static song catalog or the network.
/// </summary>
public interface IProviderSnapshotSource
{
    ProberType Provider { get; }

    Task<PlayerSnapshot> FetchAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Maps provider payloads to <c>Common</c>. The default uses the models' implicit operators, which
/// need the static song catalog; tests can replace it with a fixture normalizer.
/// </summary>
public interface IRecordNormalizer
{
    CommonPlayer Normalize(PlayerData player);

    CommonRecord Normalize(DivingFish.Models.Record record);

    CommonPlayer Normalize(LxnsPlayer player);

    CommonRecord Normalize(LxnsRecord record);
}

public sealed class ConvertingRecordNormalizer : IRecordNormalizer
{
    public CommonPlayer Normalize(PlayerData player) => player;

    public CommonRecord Normalize(DivingFish.Models.Record record) => record;

    public CommonPlayer Normalize(LxnsPlayer player) => player;

    public CommonRecord Normalize(LxnsRecord record) => record;
}

/// <summary>A DivingFish pull; the player payload already carries every record.</summary>
public sealed class DivingFishSnapshotSource(DivingFishDataSession session, IRecordNormalizer normalizer)
    : IProviderSnapshotSource
{
    public ProberType Provider => ProberType.DivingFish;

    public async Task<PlayerSnapshot> FetchAsync(CancellationToken cancellationToken = default)
    {
        PlayerData data = await session.GetPlayerDataAsync(cancellationToken);
        return new(normalizer.Normalize(data), [.. data.Records.Select(normalizer.Normalize)]);
    }
}

/// <summary>An Lxns pull; profile and records are two calls on the same cached token.</summary>
public sealed class LxnsSnapshotSource(LxnsDataSession session, IRecordNormalizer normalizer)
    : IProviderSnapshotSource
{
    public ProberType Provider => ProberType.Lxns;

    public async Task<PlayerSnapshot> FetchAsync(CancellationToken cancellationToken = default)
    {
        LxnsPlayer player = await session.GetPlayerAsync(cancellationToken);
        List<LxnsRecord> records = await session.GetRecordsAsync(cancellationToken);
        return new(normalizer.Normalize(player), [.. records.Select(normalizer.Normalize)]);
    }
}

/// <summary>An imported Lxns personal key; no refresh happens, so a 401 is final.</summary>
public sealed class LxnsPersonalSnapshotSource(string personalKey, IRecordNormalizer normalizer,
    HttpMessageHandler? handler = null, TimeSpan? timeout = null) : IProviderSnapshotSource
{
    public ProberType Provider => ProberType.Lxns;

    public async Task<PlayerSnapshot> FetchAsync(CancellationToken cancellationToken = default)
    {
        LxnsPersonalClient client = new(personalKey, handler, timeout);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                LxnsPlayer player = await client.GetPlayerAsync(null!, cancellationToken);
                List<LxnsRecord> records = await client.GetRecordsAsync(cancellationToken);
                return new(normalizer.Normalize(player), [.. records.Select(normalizer.Normalize)]);
            }
            catch (Exception exception) when (attempt == 0 &&
                                              UpstreamRequestPolicy.ShouldRetry(exception, cancellationToken))
            {
                // Personal 401s are final; 5xx/timeouts get the shared single retry.
            }
        }
    }
}

/// <summary>Builds the matching source for a linked row, sharing the provider's authorizer.</summary>
public class ProviderSnapshotSourceFactory(ProviderAuthorizerResolver authorizers, SecretProtector protector,
    IOptions<ProvidersOptions> options)
{
    public virtual IProviderSnapshotSource Create(ELink link)
    {
        IdentityLink identity = new(link.UserId.ToString(), link.Subject, RefreshTokenOf(link));
        IRecordNormalizer normalizer = new ConvertingRecordNormalizer();
        TimeSpan timeout = UpstreamRequestPolicy.Timeout(options.Value.RequestTimeoutSeconds);
        if (link.Provider == ProberType.Lxns && link.CredentialKind == CredentialKind.PersonalKey)
        {
            string key = protector.Unprotect(link.ProtectedRefreshToken
                ?? throw new InvalidOperationException("Personal-key link has no stored key."));
            return new LxnsPersonalSnapshotSource(key, normalizer, null, timeout);
        }

        return link.Provider switch
        {
            ProberType.DivingFish => new DivingFishSnapshotSource(
                new DivingFishDataSession(authorizers.Get(link.Provider), identity, null, timeout), normalizer),
            ProberType.Lxns => new LxnsSnapshotSource(
                new LxnsDataSession(authorizers.Get(link.Provider), identity, null, timeout), normalizer),
            _ => throw new ArgumentOutOfRangeException(nameof(link), link.Provider, "Unknown provider."),
        };
    }

    private string? RefreshTokenOf(ELink link) =>
        link is { CredentialKind: CredentialKind.OAuth, ProtectedRefreshToken: { } protectedToken }
            ? protector.Unprotect(protectedToken)
            : null;
}
