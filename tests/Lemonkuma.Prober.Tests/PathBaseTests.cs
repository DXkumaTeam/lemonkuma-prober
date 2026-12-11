using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using System.Net;
using Xunit;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

/// <summary>Deployment behind a proxy that mounts the app under <c>/v1</c>.</summary>
public sealed class PathBaseFactory : OAuthFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Hosting:PathBase"] = "/v1",
                ["Hosting:TrustAnyProxy"] = "true",
                ["OAuth:Issuer"] = "https://example.test/v1",
            }));
    }
}

public sealed class PathBaseTests(PathBaseFactory factory) : IClassFixture<PathBaseFactory>
{
    private static void AsUser(HttpClient client, User user) =>
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());

    [Fact]
    public async Task TheSchemaAndDocumentedPathsLiveUnderThePrefix()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/openapi.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await client.GetAsync("/v1/.well-known/openid-configuration")).StatusCode);
    }

    [Fact]
    public async Task ConsoleLinksCarryThePrefix()
    {
        factory.ResetDatabase();
        User user = await factory.CreateUserAsync("path-owner");
        HttpClient client = factory.NewClient();
        AsUser(client, user);

        HttpResponseMessage response = await client.GetAsync("/v1/console");
        string html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("href=\"/v1/console/apps/new\"", html);
    }

    /// <summary>A proxy that strips the prefix must forward it instead; links still rebase.</summary>
    [Fact]
    public async Task ForwardedPrefixRebasesAStrippedRequest()
    {
        factory.ResetDatabase();
        User user = await factory.CreateUserAsync("path-owner");
        HttpClient client = factory.NewClient();
        AsUser(client, user);

        HttpRequestMessage request = new(HttpMethod.Get, "/console");
        request.Headers.Add("X-Forwarded-Prefix", "/v1");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "example.test");
        HttpResponseMessage response = await client.SendAsync(request);
        string html = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("href=\"/v1/console/apps/new\"", html);
    }

    [Fact]
    public async Task TheRfc8414SuffixedMetadataPathIsAccepted()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/.well-known/oauth-authorization-server/v1");
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"issuer\":\"https://example.test/v1\"", body);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/.well-known/oauth-authorization-server/other")).StatusCode);
    }
}
