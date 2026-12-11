using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Models;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>
/// Joins the authorizer (#7) to the Bearer resource client (#5): every call fetches a token for the
/// link, and a 401 drops the cached token and retries once with a fresh one.
/// </summary>
public sealed class DivingFishDataSession(IProviderAuthorizer authorizer, ProviderLink link,
    HttpMessageHandler? handler = null, TimeSpan? timeout = null)
{
    public async Task<PlayerData> GetPlayerDataAsync(CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetPlayerDataAsync(cancellationToken), cancellationToken);

    public async Task<Dictionary<string, List<Record>>> GetRecordsAsync(int id,
        CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetRecordsAsync(id, cancellationToken), cancellationToken);

    public async Task<Dictionary<string, List<Record>>> GetRecordsAsync(IEnumerable<int> ids,
        CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetRecordsAsync(ids, cancellationToken), cancellationToken);

    public async Task<List<SimpleRecord>> GetRecordsInVersionAsync(IEnumerable<string> versions,
        CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.GetRecordsInVersionAsync(versions, cancellationToken), cancellationToken);

    public async Task UploadRecordsAsync(IEnumerable<Record> records,
        CancellationToken cancellationToken = default) =>
        await WithClientAsync(async client =>
        {
            await client.UploadRecordsAsync(records, cancellationToken);
            return true;
        }, cancellationToken);

    public async Task UploadRecordAsync(Record record, CancellationToken cancellationToken = default) =>
        await WithClientAsync(async client =>
        {
            await client.UploadRecordAsync(record, cancellationToken);
            return true;
        }, cancellationToken);

    public async Task<int> DeleteAllRecordsAsync(CancellationToken cancellationToken = default) =>
        await WithClientAsync(client => client.DeleteAllRecordsAsync(cancellationToken), cancellationToken);

    public async Task UploadFromHtmlAsync(string html, CancellationToken cancellationToken = default) =>
        await WithClientAsync(async client =>
        {
            await client.UploadFromHtmlAsync(html, cancellationToken);
            return true;
        }, cancellationToken);

    private async Task<T> WithClientAsync<T>(Func<DfBearerClient, Task<T>> action,
        CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await action(await CreateClientAsync(cancellationToken));
            }
            catch (DfApiException exception) when (exception.Kind == DfErrorKind.Unauthorized && attempt == 0)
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

    private async Task<DfBearerClient> CreateClientAsync(CancellationToken cancellationToken)
    {
        ProviderToken token = await authorizer.GetAccessTokenAsync(link, cancellationToken);
        return new(token.AccessToken, handler, timeout);
    }
}
