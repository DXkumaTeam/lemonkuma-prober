using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.DivingFish;
using System.Net;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class DivingFishDataSessionTests
{
    private const string EmptyPlayerJson = """
        {"username":"u","rating":0,"additional_rating":0,"nickname":"n","plate":"","records":[]}
        """;

    private static ProviderLink Link => new("user-1", "ref:abc");

    [Fact]
    public async Task UsesTheTokenForTheLink()
    {
        RecordingHandler handler = new();
        handler.Respond(json: EmptyPlayerJson);
        DivingFishDataSession session = new(new FakeAuthorizer(ProberType.DivingFish, "token-1"), Link, handler);

        await session.GetPlayerDataAsync();

        Assert.Equal("Bearer token-1", Assert.Single(handler.Requests).Authorization);
    }

    [Fact]
    public async Task UnauthorizedDropsTheTokenAndRetriesOnce()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Unauthorized, """{"status":"error","message":"expired"}""");
        handler.Respond(json: EmptyPlayerJson);
        FakeAuthorizer authorizer = new(ProberType.DivingFish, "stale", "fresh");
        DivingFishDataSession session = new(authorizer, Link, handler);

        await session.GetPlayerDataAsync();

        Assert.Equal(["Bearer stale", "Bearer fresh"], handler.Requests.Select(r => r.Authorization!));
        Assert.Equal(1, authorizer.Invalidations);
    }

    [Fact]
    public async Task SecondUnauthorizedIsNotRetriedAgain()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Unauthorized, """{"status":"error","message":"expired"}""");
        handler.Respond(HttpStatusCode.Unauthorized, """{"status":"error","message":"still expired"}""");
        FakeAuthorizer authorizer = new(ProberType.DivingFish, "stale", "fresh");
        DivingFishDataSession session = new(authorizer, Link, handler);

        DfApiException exception = await Assert.ThrowsAsync<DfApiException>(() => session.GetPlayerDataAsync());

        Assert.Equal(DfErrorKind.Unauthorized, exception.Kind);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task OtherErrorsDoNotRetry()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.TooManyRequests, """{"status":"error","message":"quota"}""");
        FakeAuthorizer authorizer = new(ProberType.DivingFish, "token-1", "token-2");
        DivingFishDataSession session = new(authorizer, Link, handler);

        DfApiException exception = await Assert.ThrowsAsync<DfApiException>(() => session.GetPlayerDataAsync());

        Assert.Equal(DfErrorKind.RateLimited, exception.Kind);
        Assert.Single(handler.Requests);
        Assert.Equal(0, authorizer.Invalidations);
    }
}
