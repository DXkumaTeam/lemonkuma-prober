using Fractions;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.DivingFish.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lemonkuma.Prober.DivingFish;

public class DfResourceClient : DfClient
{
    private sealed class SongsSnapshot
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public string? ETag { get; set; }
        public List<Song>? Songs { get; set; }
    }

    private static readonly ConditionalWeakTable<HttpMessageHandler, SongsSnapshot> s_snapshots = new();

    public DfResourceClient(UpstreamTransport transport = default)
        : base(transport.WithDefaultTimeout(UpstreamRequestPolicy.Timeout(3)))
    {
    }

    /// <summary>
    /// The full catalog, conditional on the last ETag; a 304 returns the cached list. The ETag lives
    /// in-process, keyed by handler: a restarted process's first call revalidates without one.
    /// </summary>
    public Task<List<Song>> GetSongsAsync(CancellationToken cancellationToken = default) =>
        UpstreamRequestPolicy.ExecuteAsync(() => FetchSongsAsync(cancellationToken), cancellationToken);

    private async Task<List<Song>> FetchSongsAsync(CancellationToken cancellationToken)
    {
        SongsSnapshot snapshot = s_snapshots.GetOrCreateValue(Handler);
        await snapshot.Gate.WaitAsync(cancellationToken);
        try
        {
            using HttpRequestMessage request = new(HttpMethod.Get, "/api/maimaidxprober/music_data");
            if (snapshot is { Songs: not null, ETag: { } etag })
            {
                request.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(etag));
            }

            using HttpResponseMessage response = await _httpClient.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotModified && snapshot.Songs is { } cached)
            {
                return cached;
            }

            List<Song> songs = await ReadResultAsync<List<Song>>(response, cancellationToken);
            snapshot.ETag = response.Headers.ETag?.ToString();
            snapshot.Songs = songs;
            return songs;
        }
        finally
        {
            snapshot.Gate.Release();
        }
    }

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

    /// <summary>Public liveness probe; answers <c>{"message":"ok"}</c>.</summary>
    public async Task<string> GetAliveCheckAsync(CancellationToken cancellationToken = default) =>
        (await GetAsync<AliveCheck>("/api/maimaidxprober/alive_check", cancellationToken)).Message;

    /// <summary>Today's messages (UTC+8), a bare array; field shape is passed through unchanged.</summary>
    public async Task<List<JsonElement>> GetMessagesAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<JsonElement>>("/api/maimaidxprober/message", cancellationToken);

    /// <summary>Static advertisements loaded once per upstream process; shape passed through.</summary>
    public async Task<JsonElement> GetAdvertisementsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<JsonElement>("/api/maimaidxprober/advertisements", cancellationToken);

    /// <summary>Public hit counter; every call increments and persists it.</summary>
    public async Task<int> CountViewAsync(CancellationToken cancellationToken = default) =>
        (await GetAsync<CountResponse>("/api/maimaidxprober/count_view", cancellationToken)).Views;

    /// <summary>Public fixed test player (id 636, username "DivingFish"); useful as a self-check.</summary>
    public async Task<PlayerData> GetTestDataAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<PlayerData>("/api/maimaidxprober/player/test_data", cancellationToken);

    public async Task<Dictionary<int, Fraction>> GetHotSongsAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<Dictionary<int, Fraction>>("/api/maimaidxprober/hot_music", cancellationToken);

    public async Task<List<VoteResult>> GetVoteResultAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<VoteResult>>("/api/maimaidxprober/vote_result", cancellationToken);

    public async Task<List<SimplePlayer>> GetRatingRankingAsync(CancellationToken cancellationToken = default) =>
        await GetAsync<List<SimplePlayer>>("/api/maimaidxprober/rating_ranking", cancellationToken);

    public Task<Status> GetChartStstusAsync(CancellationToken cancellationToken = default) =>
        UpstreamRequestPolicy.ExecuteAsync(
            () => GetAsync<Status>("/api/maimaidxprober/chart_stats", cancellationToken), cancellationToken);

    private record AliveCheck
    {
        [JsonPropertyName("message")]
        public required string Message { get; init; }
    }

    private record CountResponse
    {
        [JsonPropertyName("views")]
        public required int Views { get; init; }
    }
}
