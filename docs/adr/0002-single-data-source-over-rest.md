# Lemonkuma as the Ecosystem's Single Data Source, over REST

limekuma-printer (a stateless image renderer) and dxkuma-bot (the user-facing QQ bot) each currently talk to DivingFish/Lxns directly, and dxkuma-bot additionally keeps its own encrypted copy of user prober credentials. Both migrate to source all maimai DX prober data — and dxkuma-bot's stored credentials — from Lemonkuma Prober instead, making Lemonkuma the ecosystem's single authoritative data source rather than a third parallel copy of the same client code (see ADR-0001). Lemonkuma exposes this as a REST/HTTP API (matching its existing ASP.NET Core Web API scaffold and OpenApi docs) rather than gRPC, even though limekuma-printer and dxkuma-bot already share a gRPC contract (`kumabot.proto`) for image rendering — REST keeps the self-deployment story simple (browser-testable, self-documenting) without retrofitting gRPC onto the Web API scaffold. The existing limekuma-printer ↔ dxkuma-bot gRPC channel for image requests is unaffected; this decision only concerns how those two projects reach Lemonkuma for data.

## Considered alternatives

- **Partial migration (dxkuma-bot only)** — rejected: would leave limekuma-printer as a second implementation of the DivingFish/Lxns clients, undermining the reason Lemonkuma exists as a separate, decoupled project in the first place.
- **gRPC, matching the existing `kumabot.proto` pattern** — rejected: would mean discarding the already-scaffolded ASP.NET Core Web API, for a protocol that's less approachable for third parties self-deploying the service.

## Addendum: data-plane errors and masking (#20)

Data-plane paths (`/players`, `/links`, `/api`) answer one envelope, `{code, message, request_id, details?}`, with `request_id` also returned as `X-Request-Id` and echoed from that header when the caller supplies one. Status mapping is fixed: `UNAUTHENTICATED` 401, `FORBIDDEN` 403, `MASKED` 403, `NOT_FOUND` 404, `CONSENT_REQUIRED` 409, `RATE_LIMITED` 429, `UPSTREAM_ERROR` 502; a malformed query argument (for example a non-positive `page`) is `INVALID_ARGUMENT` 400, and an SD/DX id without `song_type` is `AMBIGUOUS_SONG` 409. OAuth endpoints keep the RFC-shaped `{error, error_description}` and `/mcp` keeps JSON-RPC errors.

Record pages are one-based with a fixed size of 50; out-of-range pages return an empty array so clients can page to the end. `/records/all` is the unpaged form, capped at 10,000 rows and ordered by song id, chart type and difficulty. A single record is addressed as `/records/{song_id}?song_type=standard|dx|utage`: a unique id may omit the type, while an id that exists as both SD and DX answers `AMBIGUOUS_SONG` 409 with the available options. The whole API allows any CORS origin because every data call carries a Bearer token rather than a cookie.

`{subject_ref}` resolves only through the calling app's own `Authorization` rows; a ref from another app and a revoked ref both answer 404, so existence does not leak. Personal tokens have no app and resolve only their owner's refs.

Masking is server-owned: `may_masked` is true exactly when the target is someone else, and cross-user views of a target whose binding sits in `NeedsPermission` answer `MASKED` (self still reads the stale snapshot). The bot's local `allow_other` decides whether it calls at all; it does not change this server rule. Masked fields are the whole profile/record payloads — the envelope carries no partial data.
