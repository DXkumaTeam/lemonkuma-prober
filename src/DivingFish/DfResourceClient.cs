using Fractions;
using Lemonkuma.Prober.DivingFish.Models;

namespace Lemonkuma.Prober.DivingFish;

public class DfResourceClient : DfClient
{
    public async Task<List<Song>> GetSongsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<Song>>("/api/maimaidxprober/music_data", cancellationToken);

    public async Task<Player> GetPlayerAsync(uint qq, CancellationToken cancellationToken = default) =>
        await PostAsync<object, Player>("/api/maimaidxprober/query/player", new { qq = qq.ToString(), b50 = true },
            cancellationToken);

    public async Task<Player> GetPlayerAsync(uint qq, bool best50, CancellationToken cancellationToken = default) =>
        await PostAsync<object, Player>("/api/maimaidxprober/query/player", new { qq = qq.ToString(), b50 = best50 },
            cancellationToken);

    public async Task<Player> GetPlayerAsync(string name, CancellationToken cancellationToken = default) =>
        await PostAsync<object, Player>("/api/maimaidxprober/query/player", new { username = name, b50 = true },
            cancellationToken);

    public async Task<Player> GetPlayerAsync(string name, bool best50, CancellationToken cancellationToken = default) =>
        await PostAsync<object, Player>("/api/maimaidxprober/query/player", new { username = name, b50 = best50 },
            cancellationToken);

    public async Task<Dictionary<int, Fraction>> GetHotSongsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<Dictionary<int, Fraction>>("/api/maimaidxprober/hot_music", cancellationToken);

    public async Task<List<VoteResult>> GetVoteResultAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<VoteResult>>("/api/maimaidxprober/vote_result", cancellationToken);

    public async Task<List<SimplePlayer>> GetRatingRankingAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<SimplePlayer>>("/api/maimaidxprober/rating_ranking", cancellationToken);

    public async Task<Status> GetChartStstusAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<Status>("/api/maimaidxprober/chart_stats", cancellationToken);
}
