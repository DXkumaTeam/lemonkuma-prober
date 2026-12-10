# Embedded MCP Server for 迪拉熊Agent

迪拉熊Agent (KumaAgent) is a fourth downstream consumer — a user-facing conversational AI assistant, peer to dxkuma-bot but agent/MCP-based rather than a QQ bot, deployed separately in Python. It needs to query and act on maimai DX prober data on a user's behalf through MCP tools rather than raw REST calls. Lemonkuma Prober hosts its MCP server in-process, in the same ASP.NET Core application that serves the REST API from ADR-0002 — one deployment, one data-access layer, with both REST and MCP tool implementations reading/writing through it directly rather than the MCP layer calling Lemonkuma's own REST API over HTTP. This keeps Lemonkuma the single authoritative implementation of prober data access (ADR-0001/0002) instead of adding a second copy of that logic behind an adapter.

In-process is where the tools live, not where the client runs: the server is exposed as Streamable HTTP at `/mcp` on the same application, so a separately deployed agent can reach it. It authenticates with the same authorization service as REST (ADR-0006) and every tool declares the scope it needs; "public" tools still require an authorized login, they just need no scope beyond that. Lxns's `/mcp` is the shape being mirrored.

## Considered alternative

A standalone MCP adapter project, wrapping Lemonkuma's REST API into MCP tools, was rejected for now: it separates protocol concerns from business logic, but adds a service to deploy and maintain for no benefit yet, since nothing else currently needs that separation.
