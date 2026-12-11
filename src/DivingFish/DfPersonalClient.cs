using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Models;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish;

public class DfPersonalClient(string personalToken, UpstreamTransport transport = default)
    : DfDataClient("Import-Token", personalToken, transport)
{
    public async Task<PlayerData> GetPlayerDataAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<PlayerData>("/api/maimaidxprober/player/records", cancellationToken);

    /// <summary>Checks the configured Import-Token without touching player data.</summary>
    public async Task<bool> IsTokenAvailableAsync(CancellationToken cancellationToken = default)
    {
        TokenAvailable message = await GetAsync<TokenAvailable>(
            $"/api/maimaidxprober/token_available?token={Uri.EscapeDataString(personalToken)}",
            cancellationToken);
        return string.Equals(message.Message, "ok", StringComparison.Ordinal);
    }

    private record TokenAvailable
    {
        [JsonPropertyName("message")]
        public required string Message { get; init; }
    }

    public async Task UploadRecordsAsync(IEnumerable<Record> records, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_records", records, cancellationToken);

    public async Task UploadRecordAsync(Record record, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_record", record, cancellationToken);

    public async Task<int> DeleteAllRecordsAsync(CancellationToken cancellationToken = default) =>
        await DeleteAsync("/api/maimaidxprober/player/delete_records", cancellationToken);
}
