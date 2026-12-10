namespace Lemonkuma.Prober.Lxns.Auth;

public sealed class LxnsOAuthOptions
{
    public required string ClientId { get; init; }

    public required string ClientSecret { get; init; }

    /// <summary>Must match an address registered on the application exactly.</summary>
    public required Uri RedirectUri { get; init; }

    public string Scope { get; init; } = "openid read_player";

    public Uri BaseAddress { get; init; } = new("https://maimai.lxns.net/");

    public TimeSpan DiscoveryCacheLifetime { get; init; } = TimeSpan.FromMinutes(10);

    public TimeSpan JwksCacheLifetime { get; init; } = TimeSpan.FromMinutes(5);
}
