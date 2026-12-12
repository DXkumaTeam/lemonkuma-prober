using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using System.Net;
using Xunit;

namespace Lemonkuma.Prober.Tests;

/// <summary>A deployed frontend build next to the API, as the image lays it out.</summary>
public class FrontendFactory : OAuthFactory
{
    public string Root { get; } = Directory.CreateTempSubdirectory("kuma-frontend-").FullName;

    public FrontendFactory()
    {
        Directory.CreateDirectory(Path.Combine(Root, "_app"));
        File.WriteAllText(Path.Combine(Root, "index.html"), "<!doctype html><title>spa-shell</title>");
        File.WriteAllText(Path.Combine(Root, "_app", "start.js"), "console.log('app');");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?> { ["Hosting:FrontendDistPath"] = Root }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}

/// <summary>The same bundle behind the <c>/v1</c> prefix.</summary>
public sealed class PrefixedFrontendFactory : FrontendFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Hosting:PathBase"] = "/v1",
                // An empty env value must behave like unset and fall back to the issuer.
                ["Hosting:FrontendBaseUrl"] = "",
            }));
    }
}

public sealed class FrontendHostingTests(FrontendFactory factory) : IClassFixture<FrontendFactory>
{
    private static async Task AssertShellAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("spa-shell", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task PageRoutesFallBackToTheShell()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        await AssertShellAsync(await client.GetAsync("/authorize?client_id=x"));
        await AssertShellAsync(await client.GetAsync("/console/apps/some-id"));
        await AssertShellAsync(await client.GetAsync("/bind"));
        await AssertShellAsync(await client.GetAsync("/"));
    }

    [Fact]
    public async Task AssetsAreServed()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/_app/start.js");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/javascript", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("console.log", await response.Content.ReadAsStringAsync());
    }

    /// <summary>Unknown API paths must stay API 404s, not become the SPA shell.</summary>
    [Fact]
    public async Task ApiPathsDoNotFallBack()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/api/nope");
        HttpResponseMessage mcp = await client.GetAsync("/mcp/nope");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("spa-shell", await response.Content.ReadAsStringAsync());
        Assert.NotEqual("text/html", mcp.Content.Headers.ContentType?.MediaType);
    }
}

public sealed class PrefixedFrontendHostingTests(PrefixedFrontendFactory factory)
    : IClassFixture<PrefixedFrontendFactory>
{
    [Fact]
    public async Task PagesAndAssetsLiveUnderThePrefix()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage page = await client.GetAsync("/v1/console");
        HttpResponseMessage asset = await client.GetAsync("/v1/_app/start.js");
        HttpResponseMessage api = await client.GetAsync("/v1/api/nope");

        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("spa-shell", await page.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, asset.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, api.StatusCode);
    }

    [Fact]
    public async Task ABlankFrontendBaseUrlFallsBackToTheIssuer()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response =
            await client.GetAsync("/v1/.well-known/oauth-authorization-server");

        Assert.Contains("\"authorization_endpoint\":\"" + OAuthFactory.Issuer + "/authorize\"",
            await response.Content.ReadAsStringAsync());
    }
}
