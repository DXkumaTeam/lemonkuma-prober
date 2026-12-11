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

    /// <summary>
    /// Runs an authenticated call that builds a fresh client per attempt; a first unauthorized
    /// failure invalidates the cached token and retries, as does a transient failure.
    /// </summary>
    public static async Task<T> ExecuteWithRefreshAsync<T, TClient>(Func<Task<TClient>> createClient,
        Func<TClient, Task<T>> call, Action invalidate, Func<Exception, bool> isUnauthorized,
        CancellationToken cancellationToken) =>
        await ExecuteAsync(async () => await call(await createClient()), cancellationToken,
            exception =>
            {
                if (isUnauthorized(exception))
                {
                    invalidate();
                    return true;
                }

                return ShouldRetry(exception, cancellationToken);
            });

    /// <summary>
    /// Runs an upstream call, retrying once. <paramref name="retryWhen"/> decides whether the first
    /// failure is retried (default: <see cref="ShouldRetry"/>) and may act before the retry — the
    /// data sessions drop their cached token there on a 401.
    /// </summary>
    public static async Task<T> ExecuteAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken,
        Func<Exception, bool>? retryWhen = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception exception) when (attempt == 0 &&
                                              (retryWhen is null
                                                  ? ShouldRetry(exception, cancellationToken)
                                                  : retryWhen(exception)))
            {
                // The single retry; a second failure propagates as-is.
            }
        }
    }
}
