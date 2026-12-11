using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Models;
using System.Net;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class DfResourceClientTests
{
    private const string SongsJson = """
        [{"id":"1","title":"t","type":"SD","ds":[],"level":[],"cids":[],"charts":[],
          "basic_info":{"title":"t","artist":"a","genre":"g","bpm":120,"from":"v","is_new":false}}]
        """;

    [Fact]
    public async Task SecondCallSendsTheIfNoneMatchAnd304ReturnsTheCache()
    {
        RecordingHandler handler = new();
        handler.Respond(json: SongsJson, etag: "\"v1\"");
        handler.Respond(HttpStatusCode.NotModified, "");
        DfResourceClient client = new(handler);

        List<Song> first = await client.GetSongsAsync();
        List<Song> second = await client.GetSongsAsync();

        Assert.Single(first);
        Assert.Same(first, second);
        Assert.Null(handler.Requests[0].IfNoneMatch);
        Assert.Equal("\"v1\"", handler.Requests[1].IfNoneMatch);
        Assert.Equal("/api/maimaidxprober/music_data", handler.Requests[1].Path);
    }

    [Fact]
    public async Task AChangedCatalogReplacesTheCacheAndDropsTheOldTag()
    {
        RecordingHandler handler = new();
        handler.Respond(json: SongsJson, etag: "\"v1\"");
        handler.Respond(json: SongsJson, etag: "\"v2\"");
        handler.Respond(HttpStatusCode.NotModified, "");
        DfResourceClient client = new(handler);

        await client.GetSongsAsync();
        await client.GetSongsAsync();
        await client.GetSongsAsync();

        Assert.Equal("\"v1\"", handler.Requests[1].IfNoneMatch);
        Assert.Equal("\"v2\"", handler.Requests[2].IfNoneMatch);
    }

    [Fact]
    public async Task ATransientCatalogFailureIsRetriedOnce()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.InternalServerError, """{"status":"error"}""");
        handler.Respond(json: SongsJson);
        DfResourceClient client = new(handler);

        List<Song> songs = await client.GetSongsAsync();

        Assert.Single(songs);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task CountViewReadsTheViewsField()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"views":42}""");

        int views = await new DfResourceClient(handler).CountViewAsync();

        Assert.Equal(42, views);
        Assert.Equal("/api/maimaidxprober/count_view", Assert.Single(handler.Requests).Path);
    }

    [Fact]
    public async Task AResponseWithoutETagIsNotConditionalNextTime()
    {
        RecordingHandler handler = new();
        handler.Respond(json: SongsJson);
        handler.Respond(json: SongsJson);
        DfResourceClient client = new(handler);

        await client.GetSongsAsync();
        await client.GetSongsAsync();

        Assert.Null(handler.Requests[1].IfNoneMatch);
    }
}
