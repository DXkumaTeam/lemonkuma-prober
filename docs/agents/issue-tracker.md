# Issue tracker: GitHub (DXkumaTeam)

Issues and specs for this repo live as GitHub issues under the `DXkumaTeam` org. Use the `gh` CLI for all operations, authenticated as the session's GitHub account.

Repo: `DXkumaTeam/lemonkuma-prober`. `gh` resolves it automatically from the `origin` git remote — no `-R` flags needed in the common case.

The repo is private; `gh auth status` must show an account with org access before any write.

## Conventions

- **Create an issue**: `gh issue create --title "..." --body "..."`. Leaving `--body` out opens an editor — always pass `--body` (or `--body-file`) from an agent.
- **Read an issue**: `gh issue view <id> --json title,body` for title/body, `gh issue view <id> --comments` for the discussion.
- **List issues**: `gh issue list --state open --label "<label>" --json number,title,labels`. Plain output is fine for a human, JSON when reasoning over a batch.
- **Comment on an issue**: `gh issue comment <id> --body "..."`.
- **Apply / remove labels**: `gh issue edit <id> --add-label "..."` / `--remove-label "..."`.
- **Close**: `gh issue close <id> --comment "..."` (closes and leaves the closing comment in one call).
- **Pull requests**: `gh pr create`, `gh pr view <id> --json title,body,comments`, `gh pr diff <id>`, `gh pr comment <id> --body "..."`, `gh pr edit`, `gh pr close`.

Repo labels are managed with `gh label list` / `create` / `edit` / `delete`.

Issues and PRs share one number sequence on GitHub — `#12` is either an issue or a PR, never both.

## Pull requests as a triage surface

**PRs as a request surface: no.** _(Set to `yes` if this repo treats external PRs as feature requests; `/triage` reads this flag.)_

When set to `yes`, PRs run through the same labels and states as issues, using the `gh pr` equivalents:

- **Read a PR**: `gh pr view <id> --json title,body,comments`, `gh pr diff <id>`.
- **List external PRs for triage**: `gh pr list --state open`, then drop rows whose `author_association` is `MEMBER`/`OWNER`/`COLLABORATOR` — `gh pr view <id> --json author` plus `gh api repos/{owner}/{repo}/issues/<id> --jq .author_association`, or the web UI.
- **Comment / label / close**: `gh pr comment`, `gh pr edit --add-label`/`--remove-label`, `gh pr close`.

## When a skill says "publish to the issue tracker"

Create a GitHub issue with `gh issue create`.

## When a skill says "fetch the relevant ticket"

Run `gh issue view <id> --json title,body` then `gh issue view <id> --comments`.

## Wayfinding operations

Used by `/wayfinder`. The **map** is a single issue with **child** issues as tickets. GitHub has native sub-issues and issue dependencies, so no body-marker convention is needed.

- **Map**: a single issue labelled `wayfinder:map`, holding the Notes / Decisions-so-far / Fog body. `gh issue create --title "..." --body "..."`, then `gh issue edit <id> --add-label wayfinder:map`.
- **Child ticket**: a sub-issue of the map, carrying a `wayfinder:<type>` label (`research`/`prototype`/`grilling`/`task`). `gh issue create --title "..." --body "..."`, then `gh issue edit <child> --parent <map> --add-label "wayfinder:<type>"`. Once claimed, the ticket is assigned to the driving dev.
- **Blocking**: `gh issue edit <n> --add-blocked-by <m>,<k>`. A ticket is unblocked when every blocker is closed; `gh issue view <n> --json blockedBy` shows them.
- **Frontier query**: `gh issue list --state open --json number,title,parent,assignees,blockedBy` scoped to the map's children (match `parent.number`), drop any with an open blocker or an assignee; first in map order wins.
- **Claim**: `gh issue edit <n> --add-assignee @me` — the session's first write.
- **Resolve**: `gh issue comment <n> --body "<answer>"`, then `gh issue close <n>`, then append a context pointer (link) to the map's Decisions-so-far.
