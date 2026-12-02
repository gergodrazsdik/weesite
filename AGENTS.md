# Agent instructions: Weesite

These instructions are for coding agents (Claude Code, Codex and others) working in this repo. Humans: see [CONTRIBUTING.md](CONTRIBUTING.md).

## What Weesite is

A small, open-source personal-site engine: one ASP.NET Core 11 app (Blazor static SSR) on Azure Container Apps, with hybrid search, feeds, agent support (`llms.txt`, Markdown negotiation, MCP), a private editor and OpenTofu infrastructure with its own bootstrap.

Where the truth lives:

- [docs/history/brief.md](docs/history/brief.md): the original brief, scope and stack as first planned. Read the relevant sections before any non-trivial work; where the ADRs or docs differ, they're current. It names the first deployment; that's the one exception to the rules below, not a model.
- [docs/adr/](docs/adr/README.md): decisions that refine or supersede the brief.
- [docs/engineering-notes.md](docs/engineering-notes.md): the lessons from the work so far, by topic: gotchas, measured numbers and why things are as they are.
- [docs/plan/TRACKER.md](docs/plan/TRACKER.md): what's open and next. The IDs code comments cite are explained in the frozen archives: everything to 1.0 in [docs/history/tracker-1.0.md](docs/history/tracker-1.0.md), from 1.0 to 1.1 in [docs/history/tracker-1.1.md](docs/history/tracker-1.1.md), from 1.1 to 1.2 in [docs/history/tracker-1.2.md](docs/history/tracker-1.2.md), from 1.2 to 1.3 in [docs/history/tracker-1.3.md](docs/history/tracker-1.3.md).

**Current phase: after 1.3.** Release 1.3 is out (2026-12-01, `v1.3.0`), and the first deployment runs it. From here: the waiting items in the tracker, and changes that each add a line to the changelog's Unreleased section.

## Layout

```text
AGENTS.md CLAUDE.md README.md CONTRIBUTING.md SECURITY.md SUPPORT.md CHANGELOG.md LICENSE NOTICE
justfile  local.just.example  lefthook.yml  .editorconfig  .tflint.hcl  lint configs
Containerfile  .dockerignore  the web app's container image (published to GHCR by the app workflow)
package.json  package-lock.json  the browser packages (Lit), copied into src/Weesite.Web/wwwroot/lib/ by `just vendor`
.claude/settings.json      committed Claude Code sandbox and deny rules
.agents/skills/            skills for coding agents, one folder each (.claude/skills links here): ship, release-prep, design, change-steps, visitor-input, browser-tests, mcp-test, tool-updates
.github/                   workflows/, actions/ (setup-infra-tools), rulesets/, issue and PR templates, CODEOWNERS, dependabot.yml, actionlint.yaml
docs/history/              the original design brief (exported; not edited by agents) and the trackers to 1.0, 1.1, 1.2 and 1.3 (frozen)
docs/engineering-notes.md  lessons from the work so far, by topic
docs/adr/                  architecture decision records
docs/plan/TRACKER.md       work tracker
docs/dev-setup.md          prerequisites and local setup
docs/install.md            "Install Weesite": a first install, step by step
docs/deploy.md             the deploy reference, by topic
docs/mcp.md                connecting AI apps to the MCP endpoints
docs/grammars.md           code highlighting grammars: built-in, added, how to add more
docs/accessibility.md      WCAG 2.2 AA: what the tests check, and the screen reader checklist
docs/languages.md          the site's language, the UI strings and adding a translation
docs/load-test.md          the k6 load test against test: scenarios, running it, reading the results
infra/bootstrap/           one-off OpenTofu root: state, keys, identities, GitHub environments
infra/app/                 the site's resources, one state per environment
policy/                    Rego baseline and its conftest tests
scripts/                   lint helpers, DCO/commit checks, ff-merge.sh, github-settings.sh
Weesite.slnx global.json  the .NET 11 solution (Weesite.Tests.slnf: the tests without the browser tests); Directory.Build.props and Directory.Packages.props beside it
src/  tests/               Weesite.Web, Weesite.Content, Weesite.Search, Weesite.AppHost, Weesite.ServiceDefaults; TUnit tests
native/highlight/          the code highlighter: a Rust library (syntect, bat's syntaxes) the app calls through P/Invoke (ADR 0012)
loadtest/                  the k6 script for the load-test workflow
seed/                      the sample site (placeholder identity): tests read it, Aspire loads it into Blob, the seed workflow into test
.mcp.json                  Aspire and Playwright MCP servers for coding agents
```

Not committed: `models/` (the embedding models, `just model`) and `artifacts/` (build output, test reports, `artifacts/screens/`).

Some folders have instructions of their own, an `AGENTS.md` beside a `CLAUDE.md` that imports it: `infra/`, `native/highlight/`, `tests/`, `src/Weesite.Web/`, `src/Weesite.Web/Agents/` and `.github/`. Read the folder's file before working there; it adds to this one. Keep them short, and put rules every task needs here.

Keep this tree current when you add top-level folders.

## Working agreement

- Work on feature branches (`feat/…`, `fix/…`, `docs/…`, `ci/…`, `infra/…`). **Never commit to `main`.**
- Push branches and open PRs with `gh`. The description follows the PR template: summary, tracker IDs, tests, screenshots for UI changes. **Never merge PRs**; the maintainer merges with `just merge <pr>` (fast-forward, so signatures survive). The [ship skill](.agents/skills/ship/SKILL.md) has the steps from branch to clean-up.
- Conventional Commits (`feat:`, `fix:`, `docs:`, `chore:`, `ci:`, `build:`, `test:`…); small, logical commits.
- **DCO and signatures:** always `git commit -s`, with commit signing enabled; never disable signing or pass `--no-verify`. Write the message to a file outside the repo and commit with `git commit -s -F <file>`. Tags are annotated and signed, and release tags are the maintainer's only (`just release`): agents never create, move or delete tags.
- After a PR merges, rebase remaining branches onto `main`.
- Ask before any GitHub write other than pushing your branch and creating or editing your PRs (comments, reviews, closing, labels, settings, force pushes outside your own stack).

## Stacked PRs

When one change builds on another that isn't merged yet, open a native GitHub stack with the `gh stack` extension, not PRs based on each other's branches:

- `gh stack init <branch>…` (it adopts existing branches) or `gh stack add <branch>`, commit as usual, then `gh stack submit --auto` and give each PR its real title and body with `gh pr edit`.
- The maintainer merges bottom-up with `just merge-stack <top-pr>` (fast-forwards, so signatures survive); afterwards `gh stack sync --prune` updates the rest locally.
- `sync` and `rebase` may force-push the stack's own branches (with lease). `link` and `unstack` write to GitHub: ask first. **Never `gh stack merge`**: it merges through GitHub, which drops the signatures the ruleset requires.

## Commands

Use `just` (`just --list` describes every recipe). The ones agents run:

| Recipe | What it does |
|---|---|
| `just lint` | Everything below: `lint-core`, `infra` and `highlighter`. In the Claude sandbox, `lint-core` and `highlighter` there and `infra` outside (CLAUDE.md). |
| `just lint-core` | Repository linters (the `lint` workflow): Markdown, YAML, actionlint, zizmor, pinact, shellcheck, script syntax, minify, typos, editorconfig, gitleaks, hadolint, and the script tests (`test-js`). |
| `just test-js` | Unit tests for the browser scripts' pure modules (`tests/scripts/`, `node --test`, no packages); part of `lint-core`. |
| `just infra` | Static infrastructure checks (the `infra-static` workflow): `tofu fmt` and `validate`, TFLint, Checkov, the policy tests and check. |
| `just highlighter` | The code highlighter (`native/highlight`): rustfmt, clippy, its Rust tests, and its grammars against `docs/grammars.md`'s list. |
| `just build` / `just test` | Build the solution (`-m:1`, sandbox-safe) / run the TUnit tests. |
| `just coverage` | Every suite with code coverage, merged: lines and branches (a lower bound) by project and `Weesite.Web` folder (outside the Claude sandbox, as `just test`). |
| `just format` / `just format-check` | `dotnet format`: fix / verify C# formatting and code style. |
| `just model` | Download the embedding model into `models/` (pinned and hashed), which search and its tests need. |
| `just screens` / `just browsers` | Screenshots of the key pages into `artifacts/screens/` / install the matching Chromium. |
| `just aspire` | Run the site locally with Azurite and the seed content (Aspire; Podman or Docker). |
| `just uat <pr>` | Run a pull request locally from a worktree of its own ([dev-setup](docs/dev-setup.md#trying-a-pull-request-locally)). |
| `just pin` | Pin workflow actions to full SHAs. |
| `just tool-updates` | Tool versions outside Dependabot's reach that are due an update (the `tool-updates` skill says how to take them). |
| `just version <x.y.z>` | In a release PR: set the version and date the changelog's Unreleased section. |

**Maintainer only, never run them:** `merge`, `merge-stack`, `release`, `bootstrap-*`, `google-signin`, `site-admins`, `smtp`, `restart`, `url`, `local-signin`, `github-settings`, `github-settings-check`.

Run `just lint` before every commit. The hooks run the same checks on staged files plus gitleaks, the DCO sign-off and the Conventional Commits header.

## Code principles

- **Generic and configurable.** No personal or deployment data in code, config, tests, docs or commit messages: no names, domains, hostnames, email addresses, Azure IDs or resource names of a deployment. Site identity is site settings; deployment values are GitHub environment variables and secrets. Seed content uses a placeholder identity ("Example Author"). The project name `Weesite` (`Weesite.*` namespaces, `weesite` image and resource names) is fine.
- **Modern platform, no frameworks.** HTML, CSS and JavaScript platform features (Baseline "widely available"), web components with the `ws-` prefix in the admin, ES modules through an import map, no bundler. The admin's components are written with Lit (vendored, `just vendor`; Q-0010); no other frontend framework, and the public site doesn't load Lit.
- **The public site works without JavaScript.** Scripts only enhance. The admin (`/admin`) may require JavaScript for richer editing: clean, modern ES modules and web components, no heavy or problematic dependencies (ADR 0005 amendment).
- **Strict CSP:** no inline scripts or styles, including in Razor components. The one exception is the scripts' import map, which the policy allows by its hash (`ModuleMap`, T-0225).
- **Security and accessibility by default:** sanitized Markdown, antiforgery on forms, upload checks. Accessibility is a requirement, not a nice-to-have: WCAG 2.2 AA on the public site and in the admin (semantic HTML, labels and accessible names, keyboard use, visible focus, AA contrast, no meaning by colour alone, respect for reduced motion and zoom), checked with axe in the browser tests.

## C# code

The projects build with C# 15 (`LangVersion latest`, the .NET 11 SDK) and runtime async. Some of what follows is newer than many models' training data: when you use a feature you haven't seen compile here, build before you rely on it (T-0220).

- **Outcomes are closed records.** An operation that can end several ways returns a `closed record` with one case per way (`SaveOutcome`: `ContentSaved`, `ContentInvalid`, …), not a tuple of nullables or a flag and a message. The cases are top-level records (CA1034 forbids public nested types).
- **Consumers switch without a `_` arm.** A switch expression over a closed record lists every case, so a new case fails the build (CS8509 is an error here). A statement switch that can't be an expression ends in `UnreachableException`.
- **Unions** (`union`) only for types Weesite doesn't own, where a closed record isn't possible.
- **In new code:** the `field` keyword for a property with logic in one accessor, instead of a backing field; extension blocks (`extension(T x) { … }`) for extension members, including properties.
- **Enforced by the build** (`.editorconfig`, warnings as errors): collection expressions (`[..]`, `[.. items.Where(…)]` rather than `.ToList()` where the target type allows it), primary constructors, deconstruction, file-scoped namespaces, `var`, braces. `just format` fixes most; `IDE0305` on a multi-line LINQ chain and a deconstruction's variable names need a hand.

## Infrastructure

More in [infra/AGENTS.md](infra/AGENTS.md) and [.github/AGENTS.md](.github/AGENTS.md).

- CI enforces the repo's own Rego baseline in `policy/`, plus TFLint and Checkov (`infra-static` on every PR). A Checkov exception is an inline `#checkov:skip=<check>:<reason>` in the resource. New rules come with `conftest verify` tests. An exception needs an inline waiver with a reason (`# policy:waive <rule> <reason>` above the resource; see [policy/README.md](policy/README.md)).
- Deployment-specific values go in GitHub environment variables (`TF_VAR_*`), Azure IDs in environment secrets, app secrets in the environment's Key Vault.
- Never post a full plan in a PR, issue or comment: the repo is public. Resource addresses and change counts only (`scripts/plan-summary.sh`); `scripts/infra-plan.sh` never prints the plan text.
- Agents never run `tofu apply`, `just bootstrap-apply` or `just bootstrap-migrate`, and never sign in to Azure on their own. `tofu plan` only when the maintainer asks.

## Testing

- The .NET tests use TUnit; browser tests use TUnit.Playwright with role- and label-based locators and no sleeps. The scripts' pure modules have unit tests with `node --test` (`tests/scripts/`).
- Add or update tests with every behaviour change.
- After any UI change, run `just screens` and look at the screenshots in `artifacts/screens/` before calling the change done.

## Changelog

`CHANGELOG.md` follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) from 1.0 on. A change people would notice (a feature, a fix, something removed, a security fix) adds a line under `## [Unreleased]`, in the same PR, under Added, Changed, Deprecated, Removed, Fixed or Security. Write it for someone running Weesite, not as a commit log. A release PR runs `just version <x.y.z>`, which sets the version in `Directory.Build.props` and turns Unreleased into the version's section; the maintainer tags it with `just release`.

## Work tracker

[docs/plan/TRACKER.md](docs/plan/TRACKER.md) is the single tracker. Rules:

- IDs are never reused: `T-NNNN` tasks, `F-NNNN` findings, `Q-NNNN` questions, `MT-NNNN` maintenance (package, tool and image updates, recurring checks and dated deadlines, in the Maintenance section; the `T-` ones there from before keep their IDs). Take the next one from "Next free IDs" at the top, and update it. IDs from earlier releases are explained in the frozen archives, `docs/history/tracker-1.0.md` to `tracker-1.3.md`; don't edit them. At a release, the tracker moves there as `tracker-<x.y>.md` and a fresh one starts with what's still open.
- Update the tracker **in the same PR** as the work it tracks, its PR link included: tick the item with the date and branch, and once `gh pr create` gives the number, replace the branch with the link in one more commit on the same branch. No follow-up PR for the link.
- Keep items short: a title, then the date and PR link once done. The details belong in the PR description, not the tracker.
- A task that takes more than one PR, or has parts still open, gets indented subtasks, each with its own status, date and PR link; the task's status follows them (`[~]` while any is open, `[!]` when one waits on the maintainer).
- Finished items stay in place, ticked, with date and PR link. Dropped items (`[-]`) keep a one-line reason. When a phase completes, add a one-line summary under its heading.
- Plan from **Now**, in order. Propose before starting anything larger than one PR. Ask the maintainer about `[!]` items.
- New findings and questions go into the tracker immediately, not only into chat.
- Don't add a "last updated" line: git has that.

## Local overrides

`local.just`, `lefthook-local.yml`, `CLAUDE.local.md`, `.claude/settings.local.json`, `.env.local` and `*.auto.tfvars` are personal and gitignored. Never commit them, and never put machine-specific paths, tools or secret-manager commands into committed files.

## Writing style

Precise, concise, plain English. No marketing language. Docs say what something does and when to use it.
