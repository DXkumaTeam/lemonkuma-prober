using Lemonkuma.Prober.Lxns;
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
}
