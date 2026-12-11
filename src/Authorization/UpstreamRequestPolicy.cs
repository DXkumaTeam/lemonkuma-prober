namespace Lemonkuma.Prober.Authorization;

/// <summary>Shared retry classification for upstream data calls: one retry on 5xx or transport/timeout.</summary>
public static class UpstreamRequestPolicy
{
    public static TimeSpan Timeout(int configuredSeconds) =>
        TimeSpan.FromSeconds(configuredSeconds > 0 ? configuredSeconds : 3);

    public static bool IsTransient(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: null } => true,
        HttpRequestException { StatusCode: { } status } => (int)status >= 500,
        TaskCanceledException => true,
        _ => false,
    };

    /// <summary>Caller cancellation is not retried; every transient failure is.</summary>
    public static bool ShouldRetry(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested && IsTransient(exception);
}
