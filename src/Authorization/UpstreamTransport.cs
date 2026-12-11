namespace Lemonkuma.Prober.Authorization;

/// <summary>
/// The transport bits an upstream client takes from its caller: a handler the tests substitute and
/// an explicit timeout. <c>default</c> means production defaults all the way down.
/// </summary>
public readonly record struct UpstreamTransport(HttpMessageHandler? Handler = null, TimeSpan? Timeout = null)
{
    public UpstreamTransport WithDefaultTimeout(TimeSpan fallback) =>
        Timeout is null ? this with { Timeout = fallback } : this;

    /// <summary>A handler alone is the common test wiring; the timeout then stays the caller's default.</summary>
    public static implicit operator UpstreamTransport(HttpMessageHandler handler) => new(handler);
}
