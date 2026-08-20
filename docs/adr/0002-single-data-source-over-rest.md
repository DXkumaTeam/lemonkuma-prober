# Lemonkuma as the Ecosystem's Single Data Source, over REST

limekuma-printer (a stateless image renderer) and dxkuma-bot (the user-facing QQ bot) each currently talk to DivingFish/Lxns directly, and dxkuma-bot additionally keeps its own encrypted copy of user prober credentials. Both migrate to source all maimai DX prober data — and dxkuma-bot's stored credentials — from Lemonkuma Prober instead, making Lemonkuma the ecosystem's single authoritative data source rather than a third parallel copy of the same client code (see ADR-0001). Lemonkuma exposes this as a REST/HTTP API (matching its existing ASP.NET Core Web API scaffold and OpenApi docs) rather than gRPC, even though limekuma-printer and dxkuma-bot already share a gRPC contract (`kumabot.proto`) for image rendering — REST keeps the self-deployment story simple (browser-testable, self-documenting) without retrofitting gRPC onto the Web API scaffold. The existing limekuma-printer ↔ dxkuma-bot gRPC channel for image requests is unaffected; this decision only concerns how those two projects reach Lemonkuma for data.

## Considered alternatives

- **Partial migration (dxkuma-bot only)** — rejected: would leave limekuma-printer as a second implementation of the DivingFish/Lxns clients, undermining the reason Lemonkuma exists as a separate, decoupled project in the first place.
- **gRPC, matching the existing `kumabot.proto` pattern** — rejected: would mean discarding the already-scaffolded ASP.NET Core Web API, for a protocol that's less approachable for third parties self-deploying the service.
