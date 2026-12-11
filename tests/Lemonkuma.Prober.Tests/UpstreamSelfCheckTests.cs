using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.DivingFish;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

public sealed class SelfCheckFactory : ApiFactory
{
    internal RecordingHandler Handler { get; } = new();
    internal TimeSpan? Timeout { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DfClientFactory>();
            services.AddScoped(sp => new DfClientFactory(
                sp.GetRequiredService<IOptions<ProvidersOptions>>(), new(Handler, Timeout)));
        });
    }
}

public sealed class UpstreamSelfCheckTests(SelfCheckFactory factory) : IClassFixture<SelfCheckFactory>
{
    private const string TestDataJson = """
        {"username":"DivingFish","nickname":"DivingFish","rating":0,"additional_rating":0,"plate":"",
         "records":[{"achievements":100.5,"fc":"ap","fs":"fs","song_id":101,"level":"13","level_index":0,
           "level_label":"Basic","title":"h1","type":"SD","ds":13,"dxScore":1400,"ra":320,"rate":"sss"}]}
        """;

    private async Task<string> PersonalTokenAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "self-check" };
        context.Users.Add(user);
        await context.SaveChangesAsync();

        HttpClient unauthenticated = factory.NewClient();
        unauthenticated.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());
        HttpResponseMessage response = await unauthenticated.PostAsync("/api/personal-token",
            new FormUrlEncodedContent([]));
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("token").GetString()!;
    }

    [Fact]
    public async Task AliveAndTestDataAreEchoed()
    {
        factory.ResetDatabase();
        factory.Handler.Reset();
        factory.Handler.Respond(json: """{"message":"ok"}""");
        factory.Handler.Respond(json: TestDataJson);
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage response = await client.GetAsync("/api/upstream/divingfish/self-check");
        string text = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(text);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ok", document.RootElement.GetProperty("alive").GetString());
        Assert.Equal("DivingFish",
            document.RootElement.GetProperty("test_data").GetProperty("account_name").GetString());
        Assert.Equal(1,
            document.RootElement.GetProperty("test_data").GetProperty("record_count").GetInt32());
        Assert.Equal(
            ["/api/maimaidxprober/alive_check", "/api/maimaidxprober/player/test_data"],
            factory.Handler.Requests.Select(x => x.Path));
    }

    [Fact]
    public async Task UpstreamFailureBecomesUpstreamError()
    {
        factory.ResetDatabase();
        factory.Handler.Reset();
        factory.Handler.Respond(HttpStatusCode.InternalServerError, """{"status":"error"}""");
        factory.Handler.Respond(HttpStatusCode.InternalServerError, """{"status":"error"}""");
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage response = await client.GetAsync("/api/upstream/divingfish/self-check");
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.BadGateway,
            $"{response.StatusCode} / {factory.Handler.Requests.Count} requests / {text}");
        using JsonDocument document = JsonDocument.Parse(text);

        Assert.Equal("UPSTREAM_ERROR", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, factory.Handler.Requests.Count);
    }

    [Fact]
    public async Task CheckTimeoutMapsToUpstreamError()
    {
        factory.ResetDatabase();
        factory.Handler.Reset();
        factory.Timeout = TimeSpan.FromMilliseconds(100);
        factory.Handler.DelayThenRespond(TimeSpan.FromMilliseconds(400));
        factory.Handler.DelayThenRespond(TimeSpan.FromMilliseconds(400));
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage response = await client.GetAsync("/api/upstream/divingfish/self-check");
        using JsonDocument document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Equal("UPSTREAM_ERROR", document.RootElement.GetProperty("code").GetString());
        // One alive_check per attempt, then the error; the sample read is never reached.
        Assert.Equal(2, factory.Handler.Requests.Count);
        factory.Timeout = null;
    }

    [Fact]
    public async Task CheckRequiresAToken()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/api/upstream/divingfish/self-check");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MessagesAndAdvertisementsPassThrough()
    {
        factory.ResetDatabase();
        factory.Handler.Reset();
        factory.Handler.Respond(json: """[{"id":1,"message":"hi"}]""");
        factory.Handler.Respond(json: """{"items":[{"text":"ad"}]}""");
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage messages = await client.GetAsync("/api/upstream/divingfish/messages");
        using JsonDocument messageBody = JsonDocument.Parse(await messages.Content.ReadAsStringAsync());
        HttpResponseMessage ads = await client.GetAsync("/api/upstream/divingfish/advertisements");
        using JsonDocument adBody = JsonDocument.Parse(await ads.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, messages.StatusCode);
        Assert.Equal(1, messageBody.RootElement[0].GetProperty("id").GetInt32());
        Assert.Equal(HttpStatusCode.OK, ads.StatusCode);
        Assert.Equal("ad", adBody.RootElement.GetProperty("items")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task TokenCheckEchoesAvailabilityAndUsesTheImportHeader()
    {
        factory.ResetDatabase();
        factory.Handler.Reset();
        factory.Handler.Respond(json: """{"message":"ok"}""");
        factory.Handler.Respond(HttpStatusCode.NotFound, """{"message":"non-exist"}""");
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage available =
            await client.GetAsync("/api/upstream/divingfish/token-available?import_token=imp-1");
        using JsonDocument availableBody = JsonDocument.Parse(await available.Content.ReadAsStringAsync());
        HttpResponseMessage missing =
            await client.GetAsync("/api/upstream/divingfish/token-available?import_token=bad");
        using JsonDocument missingBody = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, available.StatusCode);
        Assert.True(availableBody.RootElement.GetProperty("available").GetBoolean());
        Assert.Equal("?token=imp-1", factory.Handler.Requests[0].Query);
        Assert.Equal(HttpStatusCode.OK, missing.StatusCode);
        Assert.False(missingBody.RootElement.GetProperty("available").GetBoolean());
    }

    [Fact]
    public async Task TokenCheckRequiresTheQueryValue()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await PersonalTokenAsync());

        HttpResponseMessage response = await client.GetAsync("/api/upstream/divingfish/token-available");
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("INVALID_ARGUMENT", body.RootElement.GetProperty("code").GetString());
    }
}
