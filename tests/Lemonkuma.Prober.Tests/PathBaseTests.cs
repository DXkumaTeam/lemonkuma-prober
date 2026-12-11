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
                // Let the issuer be inferred so forwarded headers are exercised.
                ["OAuth:Issuer"] = null,
            }));
    }
}

public sealed class PathBaseTests(PathBaseFactory factory) : IClassFixture<PathBaseFactory>
{
    private static void AsUser(HttpClient client, User user) =>
        client.DefaultRequestHeaders.Add("X-Kuma-User", user.Id.ToString());

    [Fact]
    public async Task TheSchemaAndApiLiveUnderThePrefix()
    {
        factory.ResetDatabase();
        User user = await factory.CreateUserAsync("path-owner");
        HttpClient client = factory.NewClient();
        AsUser(client, user);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/openapi.json")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/v1/api/apps")).StatusCode);
    }

    /// <summary>A proxy that strips the prefix must forward it; URLs still come out prefixed.</summary>
    [Fact]
    public async Task ForwardedPrefixRebasesGeneratedUrls()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpRequestMessage request = new(HttpMethod.Get, "/.well-known/oauth-authorization-server");
        request.Headers.Add("X-Forwarded-Prefix", "/v1");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-Host", "example.test");
        HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"issuer\":\"https://example.test/v1\"", body);
        Assert.Contains("\"authorization_endpoint\":\"https://example.test/v1/authorize\"", body);
    }

    [Fact]
    public async Task TheRfc8414SuffixedMetadataPathIsAccepted()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/.well-known/oauth-authorization-server/v1");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync("/.well-known/oauth-authorization-server/other")).StatusCode);
    }
}
