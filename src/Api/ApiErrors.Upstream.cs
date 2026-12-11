namespace Lemonkuma.Prober.Api;

// The one runner beside the factories: controllers use it to project upstream failures.
public static partial class ApiErrors
{
    /// <summary>Projects a transport/timeout failure of an upstream call onto the 502 envelope.</summary>
    public static async Task<T> Upstream<T>(Func<Task<T>> action, string operation)
    {
        try
        {
            return await action();
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            throw UpstreamError($"{operation}: {exception.Message}");
        }
    }
}
