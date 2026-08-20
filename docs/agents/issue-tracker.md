# Issue tracker: Forgejo (code.srcz.one)

Issues and specs for this repo live as Forgejo issues on `code.srcz.one`. Use the `fj` CLI for all operations, authenticated as `KumaAgent`.

Repo: `ProjectKuma/lemonkuma-prober`. `fj` resolves it automatically from the `origin` git remote (`https://code.srcz.one/ProjectKuma/lemonkuma-prober.git`) — no `-H`/`-R` flags needed in the common case.

## Conventions

- **Create an issue**: `fj issue create "<title>" --body "..."`. Leaving `--body` out opens an editor — always pass `--body` (or `--body-file`) from an agent.
- **Read an issue**: `fj issue view <id> body` for title/body, `fj issue view <id> comments` for the discussion.
- **List issues**: `fj issue search --state open --labels "<label>"`. There's no `--json`/`--jq` output like `gh`/`glab` — output is plain text; pass `--style minimal` when piping to avoid ANSI/box-drawing characters.
- **Comment on an issue**: `fj issue comment <id> "..."`.
- **Apply / remove labels**: `fj issue edit <id> labels --add "..."` / `--rm "..."`.
- **Close**: `fj issue close <id> --with-msg "..."` (leaves a closing comment and closes in one call).
- **Pull requests**: Forgejo calls them PRs too. Use `fj pr create`, `fj pr view <id> body`/`comments`/`diff`, `fj pr comment <id> "..."`, `fj pr edit`, `fj pr close`. Diff/files/commits are subcommands of `fj pr view <id>`, not top-level flags.

Repo labels are managed with `fj repo labels view` / `create` / `edit` / `delete`.

## Pull requests as a triage surface

**PRs as a request surface: no.** _(Set to `yes` if this repo treats external PRs as feature requests; `/triage` reads this flag.)_

When set to `yes`, PRs run through the same labels and states as issues, using the `fj pr` equivalents:

- **Read a PR**: `fj pr view <id> body`, `fj pr view <id> comments`, `fj pr view <id> diff`.
- **List external PRs for triage**: `fj pr search --state open`, then keep only PRs whose author isn't a project member/owner (no `authorAssociation` filter exists — check manually via `fj pr view <id> body` or the web UI).
- **Comment / label / close**: `fj pr comment`, `fj pr edit labels --add`/`--rm`, `fj pr close`.

Issues and PRs use separate number spaces on Forgejo (like GitLab, unlike GitHub) — an issue `#12` and a PR `#12` can coexist.

## When a skill says "publish to the issue tracker"

Create a Forgejo issue with `fj issue create`.

## When a skill says "fetch the relevant ticket"

Run `fj issue view <id> body` then `fj issue view <id> comments`.

## Wayfinding operations

Used by `/wayfinder`. The **map** is a single issue with **child** issues as tickets.

- **Map**: a single issue labelled `wayfinder:map`, holding the Notes / Decisions-so-far / Fog body. `fj issue create "..." --body "..."`, then `fj issue edit <id> labels --add wayfinder:map`.
- **Child ticket**: an issue carrying `Part of #<map>` at the top of its body (Forgejo has no sub-issue API exposed via `fj`), and labels `wayfinder:<type>` (`research`/`prototype`/`grilling`/`task`). Once claimed, the ticket is assigned to the driving dev.
- **Blocking**: `fj` exposes no CLI for Forgejo's issue-dependency feature — fall back to a `Blocked by: #<n>, #<n>` line at the top of the description. A ticket is unblocked when every blocker is closed.
- **Frontier query**: `fj issue search --state open --labels "wayfinder:<type>"` scoped to the map's children (match `Part of #<map>` in the body), drop any with an open blocker or an assignee; first in map order wins.
- **Claim**: `fj issue assign <n> KumaAgent` — the session's first write.
- **Resolve**: `fj issue comment <n> "<answer>"`, then `fj issue close <n>`, then append a context pointer (link) to the map's Decisions-so-far.
