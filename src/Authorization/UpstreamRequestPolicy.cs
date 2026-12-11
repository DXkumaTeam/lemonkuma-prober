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

    /// <summary>Runs an upstream call, retrying once on a transient failure.</summary>
    public static async Task<T> ExecuteAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception exception) when (attempt == 0 && ShouldRetry(exception, cancellationToken))
            {
                // The single retry; a second failure propagates as-is.
            }
        }
    }
}
