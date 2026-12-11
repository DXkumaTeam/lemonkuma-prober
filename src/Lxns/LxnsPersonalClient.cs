using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Lxns.Models;

namespace Lemonkuma.Prober.Lxns;

public class LxnsPersonalClient(string userToken, UpstreamTransport transport = default)
    : LxnsDataClient("X-User-Token", userToken, transport)
{
    public async Task<Player> GetPlayerAsync(LxnsDeveloperClient client, CancellationToken cancellationToken = default)
    {
        Player player = await GetAsync<Player>("/api/v0/user/maimai/player", cancellationToken);
        player.Client = client;
        return player;
    }

    public async Task<List<Record>> GetRecordsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<Record>>("/api/v0/user/maimai/player/scores", cancellationToken);

    public async Task UploadRecordsAsync(IEnumerable<Record> records, CancellationToken cancellationToken = default) =>
        await PostAsync("/api/v0/user/maimai/player/scores", new { scores = records }, cancellationToken);
}
