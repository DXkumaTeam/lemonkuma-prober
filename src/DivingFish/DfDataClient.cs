using Lemonkuma.Prober.Authorization;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish;

public abstract class DfDataClient : DfClient
{
    protected DfDataClient(string name, string token, UpstreamTransport transport = default)
        : base(transport) =>
        _httpClient.DefaultRequestHeaders.TryAddWithoutValidation(name, token);

    // The backend reuses the "message" key for the deleted-row count on success (it's only an
    // error string on failure), so this needs its own record rather than reusing StatusResponse.
    protected async Task<int> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        using HttpResponseMessage response = await _httpClient.DeleteAsync(path, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        DeleteResponse? result =
            await response.Content.ReadFromJsonAsync<DeleteResponse>(_jsonOptions, cancellationToken);
        return result?.DeletedCount ?? 0;
    }

    private record DeleteResponse
    {
        [JsonPropertyName("message")]
        public required int DeletedCount { get; init; }
    }
}
