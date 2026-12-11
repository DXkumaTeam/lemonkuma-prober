using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Models;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>
/// Joins the authorizer (#7) to the Bearer resource client (#5): every call fetches a token for the
/// link, and a 401 drops the cached token and retries once with a fresh one.
/// </summary>
public sealed class DivingFishDataSession(IProviderAuthorizer authorizer, ProviderLink link,
    UpstreamTransport transport = default)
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
        return await UpstreamRequestPolicy.ExecuteAsync(
            () => CallAsync(action, cancellationToken), cancellationToken,
            exception =>
            {
                if (exception is DfApiException { Kind: DfErrorKind.Unauthorized })
                {
                    authorizer.Invalidate(link);
                    return true;
                }

                return UpstreamRequestPolicy.ShouldRetry(exception, cancellationToken);
            });
    }

    private async Task<T> CallAsync<T>(Func<DfBearerClient, Task<T>> action, CancellationToken cancellationToken) =>
        await action(await CreateClientAsync(cancellationToken));

    private async Task<DfBearerClient> CreateClientAsync(CancellationToken cancellationToken)
    {
        ProviderToken token = await authorizer.GetAccessTokenAsync(link, cancellationToken);
        return new(token.AccessToken, transport);
    }
}
