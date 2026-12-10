using Lemonkuma.Prober.Authorization.Server;

namespace Lemonkuma.Prober.Mcp;

/// <summary>Authenticates every /mcp request before the MCP handler sees it; failures are JSON-RPC shaped.</summary>
public sealed class McpAuthMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, BearerAuthService auth)
    {
        if (context.Request.Path.StartsWithSegments("/mcp"))
        {
            AccessTokenInfo? info = await auth.AuthenticateAsync(context, null, context.RequestAborted);
            if (info is null)
            {
                return;
            }
        }

        await next(context);
    }
}
