using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Models;
using System.Net;
using Xunit;
using DfRecord = Lemonkuma.Prober.DivingFish.Models.Record;

namespace Lemonkuma.Prober.Tests;

public class DfBearerClientTests
{
    [Fact]
    public async Task FiltersAreSentAsTheDocumentedQuery()
    {
        RecordingHandler handler = new();
        handler.Respond(json: EmptyPlayerJson);

        RecordFilter filter = new()
        {
            Genre = "流行",
            SongId = NumberFilter.Between("100", "200"),
            Achievements = NumberFilter.AtLeast("100.5"),
            IsNew = true,
            Plate = "舞",
        };
        await CreateClient(handler).GetPlayerDataAsync(filter);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("/api/maimaidxprober/player/records", request.Path);
        Assert.Equal(
            $"?genre={Uri.EscapeDataString("流行")}&song_id=100..200&achievements=100.5..&is_new=true&plate={Uri.EscapeDataString("舞")}",
            request.Query);
    }

    [Fact]
    public async Task NumberFilterCoversEachRangeForm()
    {
        RecordingHandler handler = new();
        handler.Respond(json: EmptyPlayerJson);

        await CreateClient(handler).GetPlayerDataAsync(new RecordFilter
        {
            Bpm = NumberFilter.Equal("180"),
            DXScore = NumberFilter.AtMost("4000"),
            LevelValue = NumberFilter.AnyOf("13.5", "14"),
        });

        Assert.Equal("?ds=13.5%2C14&bpm=180&dxScore=..4000", Assert.Single(handler.Requests).Query);
    }

    [Fact]
    public async Task TheFilterEchoIsExposed()
    {
        RecordingHandler handler = new();
        handler.Respond(json: FilteredPlayerJson);
        handler.Respond(json: EmptyPlayerJson);

        PlayerData filtered = await CreateClient(handler)
            .GetPlayerDataAsync(new RecordFilter { Genre = "流行" });
        PlayerData plain = await CreateClient(handler).GetPlayerDataAsync();

        Assert.Equal("流行", filtered.Filters!.Value.GetProperty("genre").GetString());
        Assert.Null(plain.Filters);
    }

    private static DfBearerClient CreateClient(RecordingHandler handler) => new("test-token", handler);

    private const string EmptyPlayerJson = """
        {"username":"u","rating":0,"additional_rating":0,"nickname":"n","plate":"","records":[]}
        """;

    private const string FilteredPlayerJson = """
        {"username":"u","rating":0,"additional_rating":0,"nickname":"n","plate":"","records":[],
         "filters":{"genre":"流行"}}
        """;

    [Fact]
    public async Task UsesBearerSchemeAndRecordsPath()
    {
        RecordingHandler handler = new();
        handler.Respond(json: EmptyPlayerJson);

        await CreateClient(handler).GetPlayerDataAsync();

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/api/maimaidxprober/player/records", request.Path);
        Assert.Equal("Bearer test-token", request.Authorization);
        Assert.Null(request.Body);
    }

    [Fact]
    public async Task GetRecordsSendsMusicIdListRatherThanUserParameters()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"123":[]}""");

        Dictionary<string, List<DfRecord>> result = await CreateClient(handler).GetRecordsAsync([123, 456]);

        Assert.True(result.ContainsKey("123"));
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/maimaidxprober/player/record", request.Path);
        Assert.Equal("""{"music_id":[123,456]}""", request.Body);
    }

    [Fact]
    public async Task GetRecordsInVersionWrapsVersionsAndReadsVerList()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"verlist":[]}""");

        List<SimpleRecord> result = await CreateClient(handler)
            .GetRecordsInVersionAsync(["maimai", "maimai PLUS"]);

        Assert.Empty(result);
        Assert.Equal("""{"version":["maimai","maimai PLUS"]}""", Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public async Task UploadFromHtmlSendsRawHtml()
    {
        RecordingHandler handler = new();
        handler.Respond();

        const string html = "<html><body>scores</body></html>";
        await CreateClient(handler).UploadFromHtmlAsync(html);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/maimaidxprober/player/update_records_html", request.Path);
        Assert.Equal("text/html", request.MediaType);
        Assert.Equal(html, request.Body);
    }

    [Fact]
    public async Task DeleteAllRecordsUsesDelete()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"message":3}""");

        int deleted = await CreateClient(handler).DeleteAllRecordsAsync();

        Assert.Equal(3, deleted);
        Assert.Equal(HttpMethod.Delete, Assert.Single(handler.Requests).Method);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "invalid token", DfErrorKind.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden, "access token 缺少权限：prober.records.read", DfErrorKind.ScopeMissing)]
    [InlineData(HttpStatusCode.Forbidden, "该用户未同意用户协议", DfErrorKind.AgreementRequired)]
    [InlineData(HttpStatusCode.Forbidden, "拒绝访问", DfErrorKind.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest, "用户不存在", DfErrorKind.UserGone)]
    [InlineData(HttpStatusCode.TooManyRequests, "已超出今日请求上限", DfErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.InternalServerError, "boom", DfErrorKind.Other)]
    public async Task ClassifiesErrors(HttpStatusCode statusCode, string message, DfErrorKind expected)
    {
        RecordingHandler handler = new();
        handler.Respond(statusCode, $$"""{"status":"error","message":"{{message}}"}""");

        DfApiException exception = await Assert.ThrowsAsync<DfApiException>(
            () => CreateClient(handler).GetPlayerDataAsync());

        Assert.Equal(expected, exception.Kind);
        Assert.Equal(statusCode, exception.StatusCode);
        Assert.Equal(message, exception.Message);
    }
}
