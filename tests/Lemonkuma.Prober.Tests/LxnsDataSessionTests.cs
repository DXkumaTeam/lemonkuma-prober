using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Lxns;
using Lemonkuma.Prober.Lxns.Models;
using System.Net;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class LxnsDataSessionTests
{
    private const string PlayerEnvelope = """
        {"success":true,"code":200,"data":{"name":"n","rating":100,"friend_code":123,"course_rank":0,"class_rank":0,"star":0}}
        """;

    private static ProviderLink Link => new("user-1", "sub:u-1");

    [Fact]
    public async Task UsesBearerTokenOnThePersonalEndpoint()
    {
        RecordingHandler handler = new();
        handler.Respond(json: PlayerEnvelope);
        LxnsDataSession session = new(new FakeAuthorizer(ProberType.Lxns, "token-1"), Link, handler);

        Player player = await session.GetPlayerAsync();

        Assert.Equal("n", player.Name);
        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("/api/v0/user/maimai/player", request.Path);
        Assert.Equal("Bearer token-1", request.Authorization);
    }

    [Fact]
    public async Task UnauthorizedDropsTheTokenAndRetriesOnce()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Unauthorized, """{"success":false,"code":401,"message":"expired"}""");
        handler.Respond(json: PlayerEnvelope);
        FakeAuthorizer authorizer = new(ProberType.Lxns, "stale", "fresh");
        LxnsDataSession session = new(authorizer, Link, handler);

        await session.GetPlayerAsync();

        Assert.Equal(["Bearer stale", "Bearer fresh"], handler.Requests.Select(r => r.Authorization!));
        Assert.Equal(1, authorizer.Invalidations);
    }

    [Fact]
    public async Task DisabledSwitchIsNotRetried()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Forbidden,
            """{"success":false,"code":403,"message":"allow third party fetch player is disabled"}""");
        FakeAuthorizer authorizer = new(ProberType.Lxns, "token-1", "token-2");
        LxnsDataSession session = new(authorizer, Link, handler);

        LxnsApiException exception = await Assert.ThrowsAsync<LxnsApiException>(() => session.GetPlayerAsync());

        Assert.Equal(LxnsApiError.PermissionDisabled, exception.Kind);
        Assert.Single(handler.Requests);
        Assert.Equal(0, authorizer.Invalidations);
    }

    [Fact]
    public async Task UploadWrapsScores()
    {
        RecordingHandler handler = new();
        handler.Respond(json: """{"success":true,"code":200}""");
        LxnsDataSession session = new(new FakeAuthorizer(ProberType.Lxns, "token-1"), Link, handler);

        await session.UploadRecordsAsync([]);

        RecordedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/v0/user/maimai/player/scores", request.Path);
        Assert.Equal("""{"scores":[]}""", request.Body);
    }
}
