namespace Lemonkuma.Prober.DivingFish.Auth;

public sealed class DfOAuthOptions
{
    /// <summary>Confidential client — a self-hosted Lemonkuma, not a public client.</summary>
    public required string ClientId { get; init; }

    public required string ClientSecret { get; init; }

    public string Scope { get; init; } = "prober.records.read";

    public Uri BaseAddress { get; init; } = new("https://auth.diving-fish.com/");

    public TimeSpan DiscoveryCacheLifetime { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan JwksCacheLifetime { get; init; } = TimeSpan.FromMinutes(5);
}
