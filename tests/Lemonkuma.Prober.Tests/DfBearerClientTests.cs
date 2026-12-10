using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.DivingFish.Models;
using System.Net;
using System.Text;
using Xunit;
using DfRecord = Lemonkuma.Prober.DivingFish.Models.Record;

namespace Lemonkuma.Prober.Tests;

public class DfBearerClientTests
{
    private sealed class RecordingHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responders = new();

        public List<RecordedRequest> Requests { get; } = [];

        public void Respond(HttpStatusCode statusCode = HttpStatusCode.OK, string json = "{}") =>
            _responders.Enqueue(_ => new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            string? body = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new(request.Method, request.RequestUri!.AbsolutePath, body,
                request.Content?.Headers.ContentType?.MediaType,
                request.Headers.Authorization?.ToString()));
            return _responders.Dequeue()(request);
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, string Path, string? Body, string? MediaType,
        string? Authorization);

    private static DfBearerClient CreateClient(RecordingHandler handler) => new("test-token", handler);

    private const string EmptyPlayerJson = """
        {"username":"u","rating":0,"additional_rating":0,"nickname":"n","plate":"","records":[]}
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
