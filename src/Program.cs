using Lemonkuma.Prober.Api;
using Lemonkuma.Prober.Authorization;
using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Mcp;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers();
builder.Services.AddCors(options =>
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()
        .WithExposedHeaders("X-Request-Id", "Retry-After")));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

builder.Services.AddDbContext<ProberDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Postgres")));
builder.Services.AddOAuthServer(builder.Configuration);
builder.Services.AddProviderIntegration(builder.Configuration);
builder.Services.AddHttpContextAccessor();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<McpTools>();

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors();

app.UseWhen(context => ApiErrorPaths.IsDataPath(context.Request.Path),
    branch => branch.UseMiddleware<ApiErrorMiddleware>());

app.UseAuthorization();

app.UseWhen(context => context.Request.Path.StartsWithSegments("/mcp"),
    branch => branch.UseMiddleware<McpAuthMiddleware>());

app.MapControllers();
app.MapMcp("/mcp");

app.Run();

public partial class Program;
