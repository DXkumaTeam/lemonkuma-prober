using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Lxns;
using Microsoft.Extensions.Options;
using System.Net;
using Xunit;

namespace Lemonkuma.Prober.Tests;

public class LxnsKeyProbeTests
{
    private const string PlayerJson = """
        {"success":true,"code":200,"data":
          {"name":"p","rating":1,"friend_code":123,"course_rank":0,"class_rank":0,"star":0}}
        """;

    [Fact]
    public async Task ATransientFailureIsRetriedOnce()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.InternalServerError, """{"success":false,"code":500}""");
        handler.Respond(json: PlayerJson);
        LxnsKeyProbe probe = new(Options.Create(new ProvidersOptions()), handler);

        Lxns.Models.Player player = await probe.VerifyAsync("key");

        Assert.Equal(123, player.FriendCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("key", handler.Requests[0].UserToken);
    }

    [Fact]
    public async Task ARejectedKeyIsNotRetried()
    {
        RecordingHandler handler = new();
        handler.Respond(HttpStatusCode.Unauthorized, """{"success":false,"code":401}""");
        LxnsKeyProbe probe = new(Options.Create(new ProvidersOptions()), handler);

        await Assert.ThrowsAsync<LxnsApiException>(() => probe.VerifyAsync("bad"));

        Assert.Single(handler.Requests);
    }
}
