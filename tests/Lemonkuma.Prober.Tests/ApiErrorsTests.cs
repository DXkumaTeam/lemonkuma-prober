using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Xunit;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;
using EState = Lemonkuma.Prober.Persistence.ProviderLinkState;
using PersistenceAuthorization = Lemonkuma.Prober.Persistence.Authorization;
using User = Lemonkuma.Prober.Persistence.User;

namespace Lemonkuma.Prober.Tests;

/// <summary>Test-only surface that exercises every envelope code and the subject resolver.</summary>
[ApiController]
public sealed class ApiProbeController(SubjectResolver subjects) : ControllerBase
{
    [HttpGet("/api/probe/secure")]
    [RequireScope(Scope.ProfileRead)]
    public object Secure() => new { ok = true };

    [HttpGet("/api/probe/records-secure")]
    [RequireScope(Scope.RecordsRead)]
    public object RecordsSecure() => new { ok = true };

    [HttpGet("/api/probe/thrown/{kind}")]
    public object Thrown(string kind) => throw kind switch
    {
        "masked" => ApiErrors.Masked(),
        "not-found" => ApiErrors.NotFound(),
        "consent" => ApiErrors.ConsentRequired(),
        "upstream" => ApiErrors.UpstreamError(),
        "rate" => ApiErrors.RateLimited(),
        _ => ApiErrors.Forbidden(),
    };

    [HttpGet("/api/probe/subject/{subjectRef}")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<object> Subject(string subjectRef, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject resolved = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        return new
        {
            user_id = resolved.UserId,
            is_self = resolved.IsSelf,
            may_masked = resolved.MayMasked,
            is_masked = resolved.IsMasked,
        };
    }

    [HttpGet("/api/probe/visibility/{subjectRef}")]
    [RequireScope(Scope.ProfileRead)]
    public async Task<object> Visibility(string subjectRef, CancellationToken cancellationToken)
    {
        AccessTokenInfo caller = BearerAuthService.Require(HttpContext);
        ResolvedSubject resolved = await subjects.ResolveAsync(caller, subjectRef, cancellationToken);
        Masking.EnsureVisible(resolved);
        return new { visible = true };
    }
}

public class ApiFactory : OAuthFactory
{
    public CapturingLoggerProvider Capture { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureLogging(logging => logging.AddProvider(Capture));
        builder.ConfigureServices(services =>
            services.AddControllers().AddApplicationPart(typeof(ApiProbeController).Assembly));
    }
}

/// <summary>Same host with the personal-token rate limit pinned to one call per minute.</summary>
public sealed class RateLimitApiFactory : ApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OAuth:PersonalTokenCallsPerMinute"] = "1",
            }));
    }
}

/// <summary>Personal-token-only instance in Production, to prove what stays reachable without third parties.</summary>
public sealed class PersonalOnlyApiFactory : ApiFactory
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseEnvironment("Production");
        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["OAuth:ThirdPartyAppsEnabled"] = "false",
            }));
    }
}

public sealed class PersonalOnlyApiTests(PersonalOnlyApiFactory factory)
    : IClassFixture<PersonalOnlyApiFactory>
{
    [Fact]
    public async Task ConsoleIsClosedButOpenApiAndPersonalTokensStay()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage console = await client.GetAsync("/console");
        Assert.Equal(HttpStatusCode.Forbidden, console.StatusCode);
        Assert.Contains("第三方应用已关闭", await console.Content.ReadAsStringAsync());
        Assert.Contains("openapi", await client.GetStringAsync("/openapi/v1.json"));

        // Personal tokens still issue and work.
        User personal = await ((ApiFactory)factory).CreateUserAsync("personal-only");
        string token = await ((ApiFactory)factory).IssueAsync(personal);
        HttpClient asUser = factory.NewClient();
        asUser.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Assert.Equal(HttpStatusCode.OK, (await asUser.GetAsync("/api/me")).StatusCode);

        // A registered app still cannot use the token endpoint.
        App app = new()
        {
            ClientId = "closed-" + Guid.NewGuid().ToString("N"),
            DeploymentKind = DeploymentKind.Public,
            ReviewState = ReviewState.Approved,
            Name = "closed",
        };
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Apps.Add(app);
            await context.SaveChangesAsync();
        }

        HttpResponseMessage tokenResponse = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(
            new Dictionary<string, string> { ["grant_type"] = "refresh_token", ["client_id"] = app.ClientId }));
        using JsonDocument body = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, tokenResponse.StatusCode);
        Assert.Equal("unauthorized_client", body.RootElement.GetProperty("error").GetString());
    }
}

public sealed class ApiErrorsTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private async Task<(User User, App App, PersistenceAuthorization Authorization)> CreateAccessAsync(
        App app, string? subjectRef = null, params Scope[] scopes)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        User user = new() { DisplayName = "api-" + Guid.NewGuid().ToString("N") };
        PersistenceAuthorization authorization = new()
        {
            User = user,
            AppId = app.Id,
            SubjectRef = subjectRef,
        };
        foreach (Scope grant in scopes.Length == 0 ? [Scope.ProfileRead] : scopes)
        {
            authorization.Scopes.Add(new AuthorizationScope { Scope = grant });
        }

        context.Users.Add(user);
        context.Authorizations.Add(authorization);
        await context.SaveChangesAsync();
        return (user, app, authorization);
    }

    private async Task<App> CreateAppAsync()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        App app = new()
        {
            ClientId = "api-" + Guid.NewGuid().ToString("N"),
            DeploymentKind = DeploymentKind.Confidential,
            ReviewState = ReviewState.Approved,
            Name = "probe",
        };
        context.Apps.Add(app);
        await context.SaveChangesAsync();
        return app;
    }

    private async Task<string> TokenAsync(User user, App app, PersistenceAuthorization authorization,
        Scope[]? scopes = null)
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AccessTokenService tokens = scope.ServiceProvider.GetRequiredService<AccessTokenService>();
        return await tokens.IssueAsync(user, app, authorization, scopes ?? [Scope.ProfileRead],
            TimeSpan.FromMinutes(5), OAuthFactory.Issuer);
    }

    private static HttpClient Bearer(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, HttpResponseMessage Response)>
        GetAsync(HttpClient client, string path, string? requestId = null)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, path);
        if (requestId is not null)
        {
            request.Headers.Add("X-Request-Id", requestId);
        }

        HttpResponseMessage response = await client.SendAsync(request);
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);
        return (response.StatusCode, document.RootElement.Clone(), response);
    }

    private void AssertLogged(string code, string path, string requestId) =>
        Assert.Contains(factory.Capture.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Category.Contains("BearerAuthService", StringComparison.Ordinal) &&
            entry.Message.Contains(code, StringComparison.Ordinal) &&
            entry.Message.Contains(path, StringComparison.Ordinal) &&
            entry.Message.Contains(requestId, StringComparison.Ordinal));

    private static void AssertEnvelope(JsonElement body, HttpStatusCode status, string code,
        string expectedRequestId)
    {
        Assert.Equal(code, body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("message").GetString()));
        Assert.Equal(expectedRequestId, body.GetProperty("request_id").GetString());
    }

    [Fact]
    public async Task MissingTokenUsesTheEnvelopeWithARequestId()
    {
        factory.ResetDatabase();
        factory.Capture.Clear();
        HttpClient client = factory.NewClient();

        (HttpStatusCode status, JsonElement body, HttpResponseMessage response) =
            await GetAsync(client, "/api/probe/secure");

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.True(body.TryGetProperty("request_id", out JsonElement requestIdElement),
            body.GetRawText() + " / headers: " + string.Join(",", response.Headers.Select(h => h.Key)));
        string requestId = requestIdElement.GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(requestId));
        Assert.Equal(requestId, response.Headers.GetValues("X-Request-Id").Single());
        AssertEnvelope(body, status, "UNAUTHENTICATED", requestId);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString());
        AssertLogged("UNAUTHENTICATED", "/api/probe/secure", requestId);
    }

    [Fact]
    public async Task MissingScopeLogsTheSameRequestIdAsTheBody()
    {
        factory.ResetDatabase();
        factory.Capture.Clear();
        App app = await CreateAppAsync();
        (User user, _, PersistenceAuthorization authorization) =
            await CreateAccessAsync(app, scopes: Scope.ProfileRead);
        HttpClient client = Bearer(factory.NewClient(), await TokenAsync(user, app, authorization));

        (HttpStatusCode status, JsonElement body, _) = await GetAsync(client, "/api/probe/records-secure");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        string requestId = body.GetProperty("request_id").GetString()!;
        AssertEnvelope(body, status, "FORBIDDEN", requestId);
        AssertLogged("FORBIDDEN", "/api/probe/records-secure", requestId);
    }

    [Fact]
    public async Task EveryErrorCodeHasTheSameShape()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (User user, _, _) = await CreateAccessAsync(await CreateAppAsync());
        Bearer(client, await factory.IssueAsync(user));

        (string Path, HttpStatusCode Status, string Code)[] cases =
        [
            ("masked", HttpStatusCode.Forbidden, "MASKED"),
            ("not-found", HttpStatusCode.NotFound, "NOT_FOUND"),
            ("consent", HttpStatusCode.Conflict, "CONSENT_REQUIRED"),
            ("upstream", HttpStatusCode.BadGateway, "UPSTREAM_ERROR"),
            ("rate", (HttpStatusCode)429, "RATE_LIMITED"),
        ];

        foreach ((string path, HttpStatusCode status, string code) in cases)
        {
            (HttpStatusCode actual, JsonElement body, _) = await GetAsync(client, $"/api/probe/thrown/{path}");
            Assert.Equal(status, actual);
            AssertEnvelope(body, status, code, body.GetProperty("request_id").GetString()!);
        }
    }

    [Fact]
    public async Task IncomingRequestIdIsKept()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();
        (User user, _, _) = await CreateAccessAsync(await CreateAppAsync());
        Bearer(client, await factory.IssueAsync(user));

        (HttpStatusCode status, JsonElement body, HttpResponseMessage response) =
            await GetAsync(client, "/api/probe/thrown/not-found", requestId: "trace-from-bot");

        Assert.Equal(HttpStatusCode.NotFound, status);
        AssertEnvelope(body, status, "NOT_FOUND", "trace-from-bot");
        Assert.Equal("trace-from-bot", response.Headers.GetValues("X-Request-Id").Single());
    }

    [Fact]
    public async Task MissingScopeIsForbidden()
    {
        factory.ResetDatabase();
        App app = await CreateAppAsync();
        (User user, _, PersistenceAuthorization authorization) =
            await CreateAccessAsync(app, scopes: Scope.ProfileRead);
        HttpClient client = Bearer(factory.NewClient(), await TokenAsync(user, app, authorization));

        (HttpStatusCode status, JsonElement body, _) = await GetAsync(client, "/api/probe/records-secure");

        Assert.Equal(HttpStatusCode.Forbidden, status);
        AssertEnvelope(body, status, "FORBIDDEN", body.GetProperty("request_id").GetString()!);
    }

    [Fact]
    public async Task OtherUserRefResolvesAsMaskableButVisible()
    {
        factory.ResetDatabase();
        App app = await CreateAppAsync();
        (User caller, _, PersistenceAuthorization callerAuth) = await CreateAccessAsync(app, "ref:caller");
        (User owner, _, _) = await CreateAccessAsync(app, "ref:owner");
        HttpClient client = Bearer(factory.NewClient(), await TokenAsync(caller, app, callerAuth));

        (HttpStatusCode status, JsonElement body, _) = await GetAsync(client, "/api/probe/subject/ref:owner");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(owner.Id, body.GetProperty("user_id").GetGuid());
        Assert.False(body.GetProperty("is_self").GetBoolean());
        Assert.True(body.GetProperty("may_masked").GetBoolean());
        Assert.False(body.GetProperty("is_masked").GetBoolean());
    }

    [Fact]
    public async Task SelfRefIsNeverMaskable()
    {
        factory.ResetDatabase();
        App app = await CreateAppAsync();
        (User user, _, PersistenceAuthorization authorization) = await CreateAccessAsync(app, "ref:self");
        HttpClient client = Bearer(factory.NewClient(), await TokenAsync(user, app, authorization));

        (HttpStatusCode status, JsonElement body, _) = await GetAsync(client, "/api/probe/subject/ref:self");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(body.GetProperty("is_self").GetBoolean());
        Assert.False(body.GetProperty("may_masked").GetBoolean());
        Assert.False(body.GetProperty("is_masked").GetBoolean());
    }

    [Fact]
    public async Task ForeignAppAndRevokedRefsAreNotFound()
    {
        factory.ResetDatabase();
        App callerApp = await CreateAppAsync();
        App foreignApp = await CreateAppAsync();
        (User caller, _, PersistenceAuthorization callerAuth) = await CreateAccessAsync(callerApp, "ref:caller");
        await CreateAccessAsync(foreignApp, "ref:foreign");
        (User revokedOwner, _, PersistenceAuthorization revoked) =
            await CreateAccessAsync(callerApp, "ref:revoked");
        revoked.RevokedAt = DateTimeOffset.UtcNow;

        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.Authorizations.Update(revoked);
            await context.SaveChangesAsync();
        }

        HttpClient client = Bearer(factory.NewClient(), await TokenAsync(caller, callerApp, callerAuth));

        (HttpStatusCode foreignStatus, JsonElement foreignBody, _) =
            await GetAsync(client, "/api/probe/subject/ref:foreign");
        Assert.Equal(HttpStatusCode.NotFound, foreignStatus);
        Assert.Equal("NOT_FOUND", foreignBody.GetProperty("code").GetString());

        (HttpStatusCode revokedStatus, JsonElement revokedBody, _) =
            await GetAsync(client, "/api/probe/subject/ref:revoked");
        Assert.Equal(HttpStatusCode.NotFound, revokedStatus);
        Assert.Equal("NOT_FOUND", revokedBody.GetProperty("code").GetString());
        Assert.NotEqual(revokedOwner.Id, Guid.Empty);
    }

    [Fact]
    public async Task NeedsPermissionMasksOthersButNotSelf()
    {
        factory.ResetDatabase();
        App app = await CreateAppAsync();
        (User caller, _, PersistenceAuthorization callerAuth) = await CreateAccessAsync(app, "ref:caller");
        (User owner, _, PersistenceAuthorization ownerAuth) = await CreateAccessAsync(app, "ref:owner");
        using (IServiceScope scope = factory.Services.CreateScope())
        {
            ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
            context.ProviderLinks.Add(new ELink
            {
                UserId = owner.Id,
                Provider = ProberType.Lxns,
                Subject = "subject-" + owner.Id,
                State = EState.NeedsPermission,
            });
            await context.SaveChangesAsync();
        }

        HttpClient otherClient = Bearer(factory.NewClient(), await TokenAsync(caller, app, callerAuth));
        (HttpStatusCode maskedStatus, JsonElement maskedBody, _) =
            await GetAsync(otherClient, "/api/probe/visibility/ref:owner");
        Assert.Equal(HttpStatusCode.Forbidden, maskedStatus);
        Assert.Equal("MASKED", maskedBody.GetProperty("code").GetString());
        Assert.True(maskedBody.GetProperty("details").GetProperty("may_masked").GetBoolean());

        HttpClient selfClient = Bearer(factory.NewClient(), await TokenAsync(owner, app, ownerAuth));
        (HttpStatusCode selfStatus, _, _) = await GetAsync(selfClient, "/api/probe/visibility/ref:owner");
        Assert.Equal(HttpStatusCode.OK, selfStatus);
    }

    [Fact]
    public async Task CorsAllowsAnyOriginAndHeader()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        using HttpRequestMessage preflight = new(HttpMethod.Options, "/api/probe/secure");
        preflight.Headers.Add("Origin", "https://console.example");
        preflight.Headers.Add("Access-Control-Request-Method", "GET");
        preflight.Headers.Add("Access-Control-Request-Headers", "authorization");
        using HttpResponseMessage response = await client.SendAsync(preflight);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("*", response.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("authorization",
            response.Headers.GetValues("Access-Control-Allow-Headers").Single().ToLowerInvariant());

        using HttpRequestMessage actual = new(HttpMethod.Get, "/api/probe/secure");
        actual.Headers.Add("Origin", "https://console.example");
        using HttpResponseMessage ok = await client.SendAsync(actual);
        Assert.Equal("*", ok.Headers.GetValues("Access-Control-Allow-Origin").Single());
        Assert.Contains("X-Request-Id",
            ok.Headers.GetValues("Access-Control-Expose-Headers").Single());
    }

    [Fact]
    public async Task HealthReportsDatabaseReadiness()
    {
        factory.ResetDatabase();

        HttpResponseMessage response = await factory.NewClient().GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OpenApiDocumentStillRenders()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.GetAsync("/openapi/v1.json");
        string body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("\"openapi\"", body);
    }

    [Fact]
    public async Task OAuthEndpointsKeepTheirOwnErrorBody()
    {
        factory.ResetDatabase();
        HttpClient client = factory.NewClient();

        HttpResponseMessage response = await client.PostAsync("/oauth/token",
            new FormUrlEncodedContent([]));
        string body = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(body);

        Assert.False(document.RootElement.TryGetProperty("code", out _));
        Assert.True(document.RootElement.TryGetProperty("error", out _));
    }
}

/// <summary>The 429 branch needs a pinned rate limit, so it gets its own host.</summary>
public sealed class BearerAuthLogTests(RateLimitApiFactory factory)
    : IClassFixture<RateLimitApiFactory>
{
    [Fact]
    public async Task RateLimitedPersonalTokenLogsTheRequestId()
    {
        factory.ResetDatabase();
        factory.Capture.Clear();
        User user = await factory.CreateUserAsync("rate");
        HttpClient client = factory.NewClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", await factory.IssueAsync(user));

        (HttpStatusCode first, _) = await SendAsync(client, "/api/probe/secure");
        (HttpStatusCode second, JsonElement body) = await SendAsync(client, "/api/probe/secure");

        Assert.Equal(HttpStatusCode.OK, first);
        Assert.Equal((HttpStatusCode)429, second);
        string requestId = body.GetProperty("request_id").GetString()!;
        Assert.Equal("RATE_LIMITED", body.GetProperty("code").GetString());
        Assert.Contains(factory.Capture.Entries, entry =>
            entry.Level == LogLevel.Warning &&
            entry.Category.Contains("BearerAuthService", StringComparison.Ordinal) &&
            entry.Message.Contains("RATE_LIMITED", StringComparison.Ordinal) &&
            entry.Message.Contains("/api/probe/secure", StringComparison.Ordinal) &&
            entry.Message.Contains(requestId, StringComparison.Ordinal));
    }

    private static async Task<(HttpStatusCode, JsonElement)> SendAsync(HttpClient client, string path)
    {
        HttpResponseMessage response = await client.GetAsync(path);
        string text = await response.Content.ReadAsStringAsync();
        using JsonDocument document = JsonDocument.Parse(text);
        return (response.StatusCode, document.RootElement.Clone());
    }
}
