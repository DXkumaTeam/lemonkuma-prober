using Lemonkuma.Prober;
using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Mcp;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()
        .WithExposedHeaders("X-Request-Id", "Retry-After")));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<ProberDbContext>();
// The proxy terminates TLS and may mount the app under a prefix; headers supply scheme, host and
// prefix. Only loopback peers are trusted unless configured otherwise.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost | ForwardedHeaders.XForwardedPrefix;
    if (builder.Configuration.GetValue("Hosting:TrustAnyProxy", false))
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
    }
});
builder.Services.Configure<HostingOptions>(builder.Configuration.GetSection("Hosting"));

builder.Services.AddDbContext<ProberDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));
builder.Services.AddOAuthServer(builder.Configuration);
// Without a persisted ring every restart re-encrypts nothing new: stored provider tokens and
// pending bindings become unreadable. Containers must mount the configured path.
if (builder.Configuration["DataProtection:KeysPath"] is { Length: > 0 } keysPath)
{
    builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}

builder.Services.AddProviderIntegration(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<McpTools>();

var app = builder.Build();

// Apply the forwarded scheme/host/prefix before anything generates URLs, then pin the configured
// path base. A stripping proxy sends no prefix header, so configure Hosting:PathBase there too.
app.UseForwardedHeaders();
string pathBase = builder.Configuration["Hosting:PathBase"]?.Trim('/') ?? "";
if (pathBase.Length > 0)
{
    app.UsePathBase("/" + pathBase);
}

if (builder.Configuration.GetValue("Database:MigrateOnStart", false))
{
    using IServiceScope scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<ProberDbContext>().Database.MigrateAsync();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseHttpsRedirection();
}

// The schema is part of the self-documenting REST contract (ADR-0002); serve it outside dev too.
// One document, so a stable unversioned path; a second version would add its own mapping.
app.MapOpenApi("/openapi.json");

app.UseCors();

// The image bundles the frontend build into wwwroot (Dockerfile copies it in). Serve the files
// directly and answer extension-less page routes with the SPA shell. Only the page prefixes are
// captured, so unknown API paths still end in a normal API 404. Without a deployed frontend the
// middleware stays off and the app is API-only.
string frontendRoot = builder.Configuration["Hosting:FrontendDistPath"] is { Length: > 0 } configuredRoot
    ? configuredRoot
    : Path.Combine(app.Environment.ContentRootPath, "wwwroot");
if (File.Exists(Path.Combine(frontendRoot, "index.html")))
{
    PhysicalFileProvider frontendFiles = new(frontendRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontendFiles });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = frontendFiles });
    app.UseWhen(
        context => FrontendPaths.IsPage(context.Request.Path)
            && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)),
        branch => branch.Use(async (context, next) =>
        {
            if (Path.HasExtension(context.Request.Path.Value))
            {
                await next();
                return;
            }

            context.Response.ContentType = "text/html; charset=utf-8";
            await context.Response.SendFileAsync(Path.Combine(frontendRoot, "index.html"));
        }));
}

app.UseWhen(context => ApiErrorPaths.IsDataPath(context.Request.Path),
    branch => branch.UseMiddleware<ApiErrorMiddleware>());

app.UseAuthorization();

app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"),
    branch => branch.UseMiddleware<McpAuthMiddleware>());

app.MapControllers();
app.MapMcp("/mcp");
app.MapHealthChecks("/health");

app.Run();

public partial class Program;
