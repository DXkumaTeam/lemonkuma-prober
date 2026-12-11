using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Lxns.Models;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class LxnsResourceClientTests
{
    private const string SongJson = """
        {"id":123,"title":"t","artist":"a","genre":"g","bpm":120,"version":1,
         "difficulties":{"standard":[],"dx":[]}}
        """;

    [Theory]
    [InlineData(123, "/api/v0/maimai/song/123")]
    [InlineData(10000, "/api/v0/maimai/song/10000")]
    [InlineData(10123, "/api/v0/maimai/song/123")]
    public async Task GetSongRevertsTheNonStandardOffset(int id, string expectedPath)
    {
        RecordingHandler handler = new();
        handler.Respond(json: SongJson);

        await new LxnsResourceClient(handler).GetSongAsync(id);

        Assert.Equal(expectedPath, Assert.Single(handler.Requests).Path);
    }

    [Fact]
    public async Task GetSongKeepsTheVersionQuery()
    {
        RecordingHandler handler = new();
        handler.Respond(json: SongJson);

        await new LxnsResourceClient(handler).GetSongAsync(10123, version: 7);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("/api/v0/maimai/song/123", request.Path);
        Assert.Equal("?version=7", request.Query);
    }

    [Fact]
    public async Task TrophyListCarriesVersionAndRequiredFlags()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"trophies":[{"id":1,"name":"t","genre":"g","description":"d"}]}""");

        List<Trophy> trophies = await new LxnsResourceClient(handler)
            .GetTrophiesAsync(version: 3, includeRequired: true);

        Trophy trophy = Assert.Single(trophies);
        Assert.Equal(1, trophy.Id);
        Assert.Equal("https://assets2.lxns.net/maimai/trophy/1.png", trophy.Url);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("/api/v0/maimai/trophy/list", request.Path);
        Assert.Equal("?version=3&required=true", request.Query);
    }

    [Fact]
    public async Task GetTrophyUsesTheDetailRoute()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"id":2,"name":"x","genre":"g"}""");

        Trophy trophy = await new LxnsResourceClient(handler).GetTrophyAsync(2);

        Assert.Equal(2, trophy.Id);
        Assert.Equal("/api/v0/maimai/trophy/2", Assert.Single(handler.Requests).Path);
    }

    [Fact]
    public async Task MissingTrophySurfacesTheApiException()
    {
        RecordingHandler handler = new();
        handler.Respond(System.Net.HttpStatusCode.NotFound,
            """{"success":false,"code":404,"message":"trophy not found"}""");

        Lxns.LxnsApiException exception = await Assert.ThrowsAsync<Lxns.LxnsApiException>(
            () => new LxnsResourceClient(handler).GetTrophyAsync(999));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, exception.StatusCode);
    }
}
