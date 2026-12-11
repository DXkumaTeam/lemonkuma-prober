using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Lxns.Models;

namespace Lemonkuma.Prober.Lxns;

/// <summary>
/// Joins the Lxns authorizer (#8) to the Bearer personal client: fetch a token per call, retry once
/// after a 401 with the cached token dropped.
/// </summary>
public sealed class LxnsDataSession(IProviderAuthorizer authorizer, ProviderLink link,
    UpstreamTransport transport = default)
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
        return await UpstreamRequestPolicy.ExecuteAsync(
            () => CallAsync(action, cancellationToken), cancellationToken,
            exception =>
            {
                if (exception is LxnsApiException { Kind: LxnsApiError.Unauthorized })
                {
                    authorizer.Invalidate(link);
                    return true;
                }

                return UpstreamRequestPolicy.ShouldRetry(exception, cancellationToken);
            });
    }

    private async Task<T> CallAsync<T>(Func<LxnsOAuthDataClient, Task<T>> action, CancellationToken cancellationToken) =>
        await action(await CreateClientAsync(cancellationToken));

    private async Task<LxnsOAuthDataClient> CreateClientAsync(CancellationToken cancellationToken)
    {
        ProviderToken token = await authorizer.GetAccessTokenAsync(link, cancellationToken);
        return new(token.AccessToken, transport);
    }
}
