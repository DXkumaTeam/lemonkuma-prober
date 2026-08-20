# Scoped API Keys for Third-Party Access, with a Path to OAuth 2.1

Third-party developers need a way to access a consenting user's data on Lemonkuma — separate from the user's own login, and separate from the four known first-party consumers (limekuma-printer, dxkuma-bot, 迪拉熊Agent, self-deploy operators). Lemonkuma adopts **scoped API keys**, not OAuth, as this primitive: a user creates a named key in account settings, tied to an application record (not free text), picks what it's for, and pastes the resulting string into whichever third-party tool they trust — the same paste-a-token motion players already do with DivingFish/Lxns today. No redirect flow, no consent-screen infrastructure to run.

Each key carries a default expiry (e.g. 90 days, renewable) so nothing stays valid silently forever, and is scoped to one user + one application, independently revocable from a user's other keys. `sync-trigger` — the one scope that actually drives Lemonkuma to act on the user's real DivingFish/Lxns account — requires explicit confirmation at creation and is shown separately from the read-only scopes, not as just another checkbox in the same list. Scope selection defaults to **purpose-based presets** ("a bot that only shows my scores," "a tool that needs to sync," "full access") rather than a raw permission checklist, since Lemonkuma's actual users are maimai DX players, not engineers — but a "customize" toggle switches to the full itemized scope list for anyone who wants precise control. REST middleware and the embedded MCP server (ADR-0003) share one authorization service (hash lookup → scope check → owner resolution) rather than each implementing their own.

No "Developer Token" equivalent exists: there is no credential that can query many users in bulk. That shape was the least defensible across every evaluation angle — it can't express per-user consent, and Lemonkuma has none of DivingFish/Lxns's years of community trust to responsibly gate manual approval of something that powerful.

## Considered alternatives

- **Clone DivingFish/Lxns's Personal + Developer Token model wholesale** — rejected: as a straight copy, Personal Token inherits `DeleteAllRecordsAsync`-shaped power with no scoping, and one-token-per-account means suspecting a leak in one integration forces rotating (and breaking) every other integration on the account. Developer Token is a multi-user, no-consent, blanket-access credential — the single riskiest shape considered.
- **Standard OAuth2/OIDC authorization-code flow (OpenIddict)** — rejected for now: never won on any evaluation angle, and structurally mismatched to the two consumers that need to authenticate soonest — dxkuma-bot (a QQ bot with no browser) and limekuma-printer (a headless gRPC worker, no end-user UI) — both would need a redirect flow neither can perform.
- **Full OAuth 2.1 with self-service Dynamic Client Registration + PKCE + Device Grant** — not rejected, deferred (see below): the strongest option on security and long-term public-platform credibility, but "weeks" of net-new work — a full authorization server — on a project whose auth code, EF Core provider, and domain layer don't exist yet.

## Revisit when

Move to the full OAuth 2.1 design above, rather than continuing to patch scoped API keys, when either becomes true:

1. Real (not hypothetical) demand shows up from third-party developers beyond the four known first-party consumers — people who need self-service client registration instead of a manually-issued key.
2. Lemonkuma's embedded MCP server needs to be exposed remotely over HTTP to clients outside the trusted boundary (ADR-0003 keeps it in-process for 迪拉熊Agent only today, which doesn't trigger this).

Self-hosted deployers are exempt from this trigger entirely — most self-deploy scenarios have no unknown-third-party audience and may never need to cross this line.
