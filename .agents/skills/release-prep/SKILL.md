---
name: release-prep
description: Prepare a Weesite release for the maintainer and tidy up after it — choosing the version, the version PR (just version, the changelog's Upgrading notes, the README's release line, the release task in the tracker), and after the maintainer's just release the tracker archive PR with AGENTS.md's and the engineering notes' links. Use when the maintainer asks to prepare, cut or plan a release, or to archive the tracker after one.
---

# Release prep

Releases follow [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and semantic versions. The agent prepares; **the maintainer merges, deploys and tags** (`just merge`, `just release`). Agents never create, move or delete tags, never run `just release`, and ask before any `gh release` write. `scripts/release.sh` says what both recipes do.

Earlier releases as examples: `git log --oneline --grep 'chore(release)'` (the version PRs) and `git log --oneline --grep 'archived, a fresh tracker'` (the archives).

## 1. Before the version PR

1. Read `CHANGELOG.md`'s `## [Unreleased]`: is everything since the last release there, in words for someone running Weesite? Compare with `git log v<last>..origin/main --oneline`. Missing lines go in now (or in the version PR).
2. Choose the version and say why:
   - **patch** (`x.y.Z`): fixes only;
   - **minor** (`x.Y.0`): new features, or removing one an upgrade must act on (1.3.0 removed the DNS zone);
   - **major**: the maintainer's call; ask.
3. Check what's waiting: the tracker's Now and `[!]` items, open PRs, and `just tool-updates`. Ask the maintainer whether anything due should go in first; what they leave out is noted in the release task.
4. Is there anything an install must do to upgrade (a bootstrap apply, a new setting, a moved resource)? Each needs an "Upgrading from <last>" step.

## 2. The version PR

On a branch `chore/release-x.y.z`:

1. `just version x.y.z`: sets `<Version>` in `Directory.Build.props` and puts `## [x.y.z] - <date>` (UTC) under the `## [Unreleased]` heading, so what was there becomes the version's and Unreleased starts empty.
2. If an install must act: `### Upgrading from <last>` first in the section, the steps in order, written for the person running the install, with commands and links to `docs/deploy.md`. Releases without one say nothing.
3. `README.md`'s `**Release x.y.**` line, for a minor or major.
4. The tracker: a task "Release x.y.z (maintainer, <date>)" with what makes it this kind of version, and subtasks: anything that must land first, `just version` (this PR), the maintainer's merge, deploy and `just release`, the archive (section 3), and anything after.
5. Commit `chore(release): x.y.z`, with the version's reason in the body; PR (the `ship` skill). Run `just lint-core`. (`just version` refuses an empty Unreleased; `just release` refuses a version without its section.)

Then the maintainer merges, lets prod deploy, and runs `just release`: the signed tag `vx.y.z`, the GitHub release with the section as notes, and `stable` moved to it.

## 3. After the tag: the archive PR

On a branch `docs/tracker-x-y-archive`, once `vx.y.z` exists (`git fetch --tags`):

1. `docs/history/tracker-x.y.md`: the tracker as it stands, with the archive header the last archive has (title "from release <last> to x.y", the quote line "Archive, closed at release x.y (<date>)…" linking the changelog, the tracker and the earlier archives). Tick the release task's done steps there first, with the PR links.
2. `docs/plan/TRACKER.md`, fresh: the same intro and legend, the archives list with the new one, "Next free IDs" unchanged (IDs carry on), and only what's still open, as it was: Now, Maintenance, Tasks, Findings, Questions.
3. `AGENTS.md`: the "Current phase" paragraph (release, date, tag), the `docs/history/` line in the layout tree, and the archive list under "Where the truth lives".
4. `docs/engineering-notes.md`: its intro's releases and archive list.
5. Check that no link points at the old tracker for an item that moved: `grep -rn 'TRACKER.md#'`.
6. Commit `docs(tracker): x.y archived, a fresh tracker for what's open`; PR.

## 4. Afterwards, if the maintainer asks

- Older releases marked superseded ("Superseded by x.y.z, the only supported release", linking `SECURITY.md`'s supported versions): a GitHub write, so the maintainer's word first, release by release (T-0241).
- A manual test plan for what changed since the last release: grouped by area, each with what to try and what should happen, and which parts can be tried locally (`just uat <pr>`, `docs/dev-setup.md`) and which only on test or prod (replicas, Key Vault, Application Insights, real phones).
