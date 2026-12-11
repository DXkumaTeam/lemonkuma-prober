using Lemonkuma.Prober.DivingFish.Models;

namespace Lemonkuma.Prober.DivingFish;

public class DfPersonalClient(string personalToken, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    : DfDataClient("Import-Token", personalToken, handler, timeout)
{
    public async Task<PlayerData> GetPlayerDataAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<PlayerData>("/api/maimaidxprober/player/records", cancellationToken);

    /// <summary>Checks the configured Import-Token without touching player data.</summary>
    public async Task<bool> IsTokenAvailableAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<bool>("/api/maimaidxprober/token_available", cancellationToken);

    public async Task UploadRecordsAsync(IEnumerable<Record> records, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_records", records, cancellationToken);

    public async Task UploadRecordAsync(Record record, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/maimaidxprober/player/update_record", record, cancellationToken);

    public async Task<int> DeleteAllRecordsAsync(CancellationToken cancellationToken = default) =>
        await DeleteAsync("/api/maimaidxprober/player/delete_records", cancellationToken);
}
