using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Mcp;
using Lemonkuma.Prober.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()
        .WithExposedHeaders("X-Request-Id", "Retry-After")));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks().AddDbContextCheck<ProberDbContext>();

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
