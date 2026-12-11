using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Models;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish;

/// <summary>
/// DivingFish's resource-server endpoints authenticated with a user's OAuth access token. The
/// token itself decides whose data is read — none of these methods take qq/username. Tokens are
/// exchanged elsewhere; this class only carries one.
/// </summary>
public class DfBearerClient(string accessToken, UpstreamTransport transport = default)
    : DfDataClient("Authorization", $"Bearer {accessToken}", transport)
{
    public async Task<PlayerData> GetPlayerDataAsync(CancellationToken cancellationToken = default) =>
        await GetPlayerDataAsync(null, cancellationToken);

    /// <summary>Full pull, optionally narrowed server-side; the response echoes active filters.</summary>
    public async Task<PlayerData> GetPlayerDataAsync(RecordFilter? filter,
        CancellationToken cancellationToken = default)
    {
        string path = "/api/maimaidxprober/player/records" + (filter?.ToQuery() ?? "");
        return await GetAsync<PlayerData>(path, cancellationToken);
    }

    public async Task<Dictionary<string, List<Record>>> GetRecordsAsync(int id,
        CancellationToken cancellationToken = default) => await GetRecordsAsync([id], cancellationToken);

    public async Task<Dictionary<string, List<Record>>> GetRecordsAsync(IEnumerable<int> ids,
        CancellationToken cancellationToken = default) =>
        await PostAsync<object, Dictionary<string, List<Record>>>("/api/maimaidxprober/player/record",
            new { music_id = ids }, cancellationToken);

    // Kept because existing callers use it; DivingFish documents the endpoint as compatibility-only
    // now that /player/records takes plate/version filters.
    public async Task<List<SimpleRecord>> GetRecordsInVersionAsync(IEnumerable<string> versions,
        CancellationToken cancellationToken = default)
    {
        PlateResponse response = await PostAsync<object, PlateResponse>("/api/maimaidxprober/player/plate",
            new { version = versions }, cancellationToken);
        return response.VerList;
    }

    public async Task UploadRecordsAsync(IEnumerable<Record> records, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_records", records, cancellationToken);

    public async Task UploadRecordAsync(Record record, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_record", record, cancellationToken);

    public async Task<int> DeleteAllRecordsAsync(CancellationToken cancellationToken = default) =>
        await DeleteAsync("/api/maimaidxprober/player/delete_records", cancellationToken);

    public async Task UploadFromHtmlAsync(string html, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_records_html", html, "text/html", cancellationToken);

    private record PlateResponse
    {
        [JsonPropertyName("verlist")]
        public required List<SimpleRecord> VerList { get; init; }
    }
}
