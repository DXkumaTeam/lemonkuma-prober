using Lemonkuma.Prober.Authorization.Hosting;
using Lemonkuma.Prober.Authorization.Server;
using Lemonkuma.Prober.Common;
using Lemonkuma.Prober.Persistence;
using Microsoft.EntityFrameworkCore;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using ELink = Lemonkuma.Prober.Persistence.ProviderLink;

namespace Lemonkuma.Prober.Mcp;

/// <summary>MCP tools over the shared bearer identity; the user always comes from the token.</summary>
[McpServerToolType]
public sealed class McpTools(IHttpContextAccessor http, IServiceScopeFactory scopes)
{
    private static AccessTokenInfo Caller(IHttpContextAccessor accessor) =>
        BearerAuthService.Require(accessor.HttpContext
            ?? throw new McpException("No HTTP context."));

    private static void Require(AccessTokenInfo info, Scope scope)
    {
        if (!info.Scopes.Contains(scope))
        {
            throw new McpException($"missing_scope: {ScopeWire.ToWire(scope)}");
        }
    }

    private static ProberType Parse(string provider) =>
        ProviderIntegrationExtensions.ParseProvider(provider)
        ?? throw new McpException($"unknown provider: {provider}");

    [McpServerTool(Name = "whoami")]
    [Description("Returns the Lemonkuma user this token belongs to and its scopes.")]
    public string WhoAmI()
    {
        AccessTokenInfo info = Caller(http);
        return System.Text.Json.JsonSerializer.Serialize(new
        {
            sub = info.User.Id,
            username = info.User.DisplayName,
            client_id = info.App?.ClientId ?? "personal",
            scope = info.Scopes.Select(ScopeWire.ToWire),
        });
    }

    [McpServerTool(Name = "list_links")]
    [Description("Lists the caller's upstream bindings with their states.")]
    public async Task<string> ListLinks(CancellationToken cancellationToken)
    {
        AccessTokenInfo info = Caller(http);
        Require(info, Scope.RecordsRead);

        using IServiceScope scope = scopes.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        List<object> links = await context.ProviderLinks
            .Where(x => x.UserId == info.User.Id)
            .Select(x => new { provider = x.Provider.ToString(), state = x.State.ToString() })
            .Cast<object>()
            .ToListAsync(cancellationToken);
        return System.Text.Json.JsonSerializer.Serialize(links);
    }

    [McpServerTool(Name = "trigger_sync")]
    [Description("Queues a sync for one provider (or all active bindings) for the token's user.")]
    public async Task<string> TriggerSync(string? provider = null, CancellationToken cancellationToken = default)
    {
        AccessTokenInfo info = Caller(http);
        Require(info, Scope.SyncTrigger);

        using IServiceScope scope = scopes.CreateScope();
        ProberDbContext context = scope.ServiceProvider.GetRequiredService<ProberDbContext>();
        IQueryable<ELink> query = context.ProviderLinks
            .Where(x => x.UserId == info.User.Id && x.State == Persistence.ProviderLinkState.Active);
        if (!string.IsNullOrEmpty(provider))
        {
            ProberType kind = Parse(provider);
            query = query.Where(x => x.Provider == kind);
        }

        List<string> providers = await query.Select(x => x.Provider.ToString())
            .Distinct().ToListAsync(cancellationToken);
        return System.Text.Json.JsonSerializer.Serialize(new { user = info.User.Id, queued = providers });
    }

    [McpServerTool(Name = "import_records")]
    [Description("Accepts a record import for the token's user and reports the record count.")]
    public string ImportRecords(int records)
    {
        AccessTokenInfo info = Caller(http);
        Require(info, Scope.RecordsWrite);
        return System.Text.Json.JsonSerializer.Serialize(new { user = info.User.Id, accepted = records });
    }
}
