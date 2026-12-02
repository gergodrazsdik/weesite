---
name: ship
description: Take a Weesite change from a branch to a pull request the maintainer can merge, and tidy up after the merge. Covers the branch, the checks to run for what changed, signed and signed-off commits, the PR body from the template, the tracker tick and its PR link in the same PR, stacked PRs with gh stack, rebasing after a merge (and its usual conflicts), and deleting merged branches. Use when committing, opening or updating a PR, stacking PRs, rebasing, or cleaning up after a merge.
---

# Ship a change

The rules are in the root `AGENTS.md` (working agreement, stacked PRs, tracker, changelog); this is the order to apply them in, and the gotchas. Lines marked **Claude sandbox** apply only where Claude Code's Bash sandbox is on (`.claude/settings.json`); other agents skip them.

## 1. Start

1. `git status --short --branch`: don't start on top of someone's uncommitted work.
2. Branch from an up-to-date `main`: `git fetch origin`, then `git switch -c <type>/<short-name> origin/main`. Types: `feat/`, `fix/`, `docs/`, `ci/`, `build/`, `infra/`, `chore/`, `test/`.
3. One PR per logical change. More than one PR's worth: propose the split first (the `design` skill).
4. Building on a PR that isn't merged yet, or touching the files it changes: stack on it (section 6) rather than branching from `main` and meeting the conflicts later.

**Claude sandbox:** `git fetch`, `git push` and anything else over SSH run outside it, as their own calls. So does `git switch` (or `checkout`) between branches that differ in `.agents/skills/` or `.claude/skills`: the sandbox write-protects them, and a switch inside stops halfway, with HEAD on the old branch and the index on the new one. If that happens, check `git diff --cached --stat <new branch>` is empty, then `git checkout -f <new branch>` outside.

## 2. Check what you changed

| Changed | Run |
|---|---|
| anything | `just lint-core` (Markdown, YAML, scripts, typos, editorconfig, gitleaks, the script tests) |
| C# | `just build`; `dotnet test --solution Weesite.Tests.slnf` (its own call); `dotnet format whitespace --folder --verify-no-changes` |
| UI (Razor, CSS, scripts) | the browser tests of that area (`dotnet test --project tests/Weesite.Web.EndToEnd -- --treenode-filter "/*/*/<Class>/*"`), then `just screens` and look at `artifacts/screens/` (the `browser-tests` skill) |
| `infra/`, `policy/`, `setup-infra-tools` | `just infra` (outside the Claude sandbox) |
| `native/highlight/` | `just highlighter` |
| browser scripts' pure modules | `just test-js` (in `lint-core`) |

Say in the PR what you ran and what you didn't, and why. A recipe you skipped because nothing in its area changed is fine; a failing check isn't left for CI to find.

## 3. Commit

1. Stage by name: `git add <paths>`. Never `git add -A` or `git add .`. **Claude sandbox:** sandboxed commands leave empty placeholder files in the work tree for a moment (`.bashrc`, `.gitconfig`, `.idea`, `.claude/agents` and the like, listed as untracked): they aren't yours.
2. Write the message to a file outside the repo (a scratch directory), with an absolute path:
   - header: Conventional Commits, with the tracker IDs: `feat(contact): ask a send without the proof of work again (T-0242)`;
   - body: what changes and why, wrapped at 72; no deployment data (names, domains, IDs);
   - the trailers your tool adds for AI co-authorship.
3. `git commit -s -F <file>`, as its own call: no `cd … &&`, pipe, heredoc or `$(...)` around it, or the **Claude sandbox** keeps it inside, where signing fails with `No secret key`. Never `--no-verify` or `--no-gpg-sign`; the hooks run lint, gitleaks, the DCO sign-off and the header check.
4. Check it: `git log -1 --format='%h %G? %s'` shows `G`. **Claude sandbox:** inside it shows `E` (no keyring): check outside.

## 4. Tracker and changelog, in the same PR

- **Changelog:** a change someone running Weesite would notice gets a line under `## [Unreleased]` (Added, Changed, Deprecated, Removed, Fixed, Security), written for them, not as a commit log. CI tools, tests and agent docs don't.
- **Tracker** (`docs/plan/TRACKER.md`): new items take the next IDs from "Next free IDs" (update it); the item you finish is ticked with the date. Findings and questions you hit go in now, not only into the PR.
- **The PR link goes in the same PR.** Tick the item with the date and the branch (ending its line with "— 2026-12-02, branch `fix/x`") in the work's commit. Once `gh pr create` gives the number, replace the branch with the link in one more commit on the same branch, `docs(tracker): <ID> links #<n>`, and push it. No follow-up PR just for the link (there were 94 of those up to release 1.3). A stacked PR does the same in its own branch.

## 5. Push and open the PR

1. `git push -u origin <branch>` (its own call; **Claude sandbox:** outside).
2. Write the body from `.github/PULL_REQUEST_TEMPLATE.md` into a file: Summary (what and why, the decisions a reviewer should check), Tracking, Tests (what you ran, with counts, and what you didn't), Screenshots (UI only) and Infrastructure (resource addresses and change counts only, never a plan: the repo is public) or delete them, the checklist with its boxes ticked honestly. End with your tool's attribution line, if it has one.
3. `gh pr create --title "<the commit header>" --body-file <file>` (its own call).
4. The tracker link commit (section 4), push, and `gh pr edit <n> --body-file <file>` whenever the body no longer matches the commits.

Then stop: **never merge**. The maintainer merges with `just merge <pr>` (a fast-forward, so the signatures survive). Comments, reviews, labels, closing and force pushes outside your own stack need the maintainer's yes.

## 6. Stacked PRs

- `gh stack init <bottom-branch> <top-branch>` adopts existing branches, `gh stack add <branch>` starts the next; commit as usual.
- `gh stack submit --auto` pushes and opens the PRs as drafts: then `gh pr ready <n>` for each, and `gh pr edit <n> --title … --body-file …`.
- **Claude sandbox:** `gh stack submit`, `push`, `rebase` and `sync` run outside it.
- Never `gh stack merge` (it merges through GitHub, which drops the signatures the ruleset requires); `link` and `unstack` write to GitHub: ask first. The maintainer merges bottom-up with `just merge-stack <top-pr>`.

## 7. After the merge

1. `git switch main`, `git pull --ff-only` (**Claude sandbox:** outside).
2. Delete the merged branch: `git branch -d <branch>`, then `git fetch --prune`. **Claude sandbox:** run both outside it: inside, git can't write `.git/config`, so the branch goes but its `[branch "<name>"]` section stays behind. Check with `git config --get-regexp '^branch\.'` and remove leftovers with `git config --remove-section branch.<name>`.
3. **Claude sandbox:** a sandboxed command can leave an empty `.git/config.lock`; then every config write fails ("could not lock config file", `push -u` can't set its upstream). If no git process runs (`pgrep -a git`), `rm -f .git/config.lock` outside.
4. In a stack, `gh stack sync --prune` updates the rest. Run from `main` it can fail with "belongs to multiple stacks": delete the merged branches by hand as above.
5. Rebase what's still open onto `main` (section 8).

## 8. Rebasing

`git fetch origin`, `git rebase origin/main`, one commit's conflicts at a time, `GIT_EDITOR=true git rebase --continue` (signs each commit again: **Claude sandbox:** outside). Push with `git push --force-with-lease` only to your own branch or stack.

Regenerate rather than merge by hand:

| Conflict in | Do |
|---|---|
| `docs/plan/TRACKER.md` "Next free IDs" | take main's numbers; if an ID you added is now taken, renumber yours (and every place that cites it) to the next free ones |
| `CHANGELOG.md` Unreleased | keep both lines, in the order of the section |
| `src/Weesite.Web/wwwroot/lib/` | `just vendor` from the merged `package-lock.json` |
| `package-lock.json` | take main's, then `npm install` your change again |
| `.github/actions/setup-infra-tools/requirements.txt` | regenerate with the commands at its top |
| `native/highlight/Cargo.lock` | take main's, then build (`just highlighter`) so Cargo records your change again |

After the rebase, run the checks of section 2 for what you changed before pushing.
