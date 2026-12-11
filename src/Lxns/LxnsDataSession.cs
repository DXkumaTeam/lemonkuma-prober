using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Lxns.Models;

namespace Lemonkuma.Prober.Lxns;

/// <summary>
/// Joins the Lxns authorizer (#8) to the Bearer personal client: fetch a token per call, retry once
/// after a 401 with the cached token dropped.
/// </summary>
public sealed class LxnsDataSession(IProviderAuthorizer authorizer, ProviderLink link,
    HttpMessageHandler? handler = null, TimeSpan? timeout = null)
{
    public async Task<Player> GetPlayerAsync(CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetPlayerAsync(cancellationToken), cancellationToken);

    public async Task<List<Record>> GetRecordsAsync(CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetRecordsAsync(cancellationToken), cancellationToken);

    public async Task UploadRecordsAsync(IEnumerable<Record> records,
        CancellationToken cancellationToken = default) =>
        await WithClientAsync(async client =>
        {
            await client.UploadRecordsAsync(records, cancellationToken);
            return true;
        }, cancellationToken);

    private async Task<T> WithClientAsync<T>(Func<LxnsOAuthDataClient, Task<T>> action,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await action(await CreateClientAsync(cancellationToken));
            }
            catch (LxnsApiException exception) when (exception.Kind == LxnsApiError.Unauthorized && attempt == 0)
            {
                authorizer.Invalidate(link);
            }
            catch (Exception exception) when (attempt == 0 &&
                                               UpstreamRequestPolicy.ShouldRetry(exception, cancellationToken))
            {
                // One retry for 5xx, transport failures and timeouts; 429 stays single-shot.
            }
        }
    }

    private async Task<LxnsOAuthDataClient> CreateClientAsync(CancellationToken cancellationToken)
    {
        ProviderToken token = await authorizer.GetAccessTokenAsync(link, cancellationToken);
        return new(token.AccessToken, handler, timeout);
    }
}
