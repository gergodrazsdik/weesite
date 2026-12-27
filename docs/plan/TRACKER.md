# Weesite work tracker

What's open and next, from release 1.3 on. Agents keep it current; humans skim it. Rules are in [AGENTS.md](../../AGENTS.md#work-tracker); decisions are in the [ADRs](../adr/README.md). The IDs that code comments and docs cite are explained in the archives: from the first commit to 1.0 in [tracker-1.0.md](../history/tracker-1.0.md), from 1.0 to 1.1 in [tracker-1.1.md](../history/tracker-1.1.md), from 1.1 to 1.2 in [tracker-1.2.md](../history/tracker-1.2.md), from 1.2 to 1.3 in [tracker-1.3.md](../history/tracker-1.3.md); the lessons are in the [engineering notes](../engineering-notes.md).

Legend: [ ] todo · [~] in progress · [x] done · [-] dropped · [!] blocked/needs a decision

Next free IDs: T-0247, F-0348, Q-0019, MT-0014.

## Now

<!-- the next 3–5 items, in order; agents pick work from here -->

1. Tool updates as they come due (MT-0008, MT-0009): Mailpit v1.35.0 from 2026-12-18 (v1.35.1 from 2026-12-20), Checkov 3.4.15 from 2026-12-20
1. Waiting: the runtime base image's rebuild with libc 2.43-2ubuntu2.8 (T-0133, F-0346), Checkov's dependencies with 3.4.15 (T-0132), ASP.NET Core's form fix (MT-0001), and dynamic registration off in July 2027 (T-0134)

## Maintenance

Upkeep rather than new work: package, tool and image updates, recurring checks, and dated deadlines. New items here take `MT-NNNN` IDs (maintainer, 2026-11-29); those from before keep their `T-` IDs.

- [ ] T-0132 Check Checkov's dependencies again, with each Checkov update and by 2026-12-14 at the latest (maintainer, 2026-11-14): whether Checkov still pins asteval 1.0.6 (the lock in `.github/actions/setup-infra-tools/requirements.txt` overrides it to 1.0.9; drop the override once Checkov allows a fixed version), and whether ecdsa has a fixed version for GHSA-wj6h-64fc-37mp (allowed in `dependency-review.yml`; remove the exception then). Regenerate the lock with the commands at its top, run `grype dir:` on an environment installed from it, and check that Checkov still scans `infra/app`
  - Checked 2026-11-16: Checkov's newest, 3.4.5, still pins asteval 1.0.6, so the override stays; no advisory affects asteval 1.0.9. ecdsa still has no fixed version (the lock has the newest, 0.19.2), so the exception stays. Checkov updated to 3.4.3, the newest release two weeks old, with only Checkov moving in the lock — 2026-11-16, [#338](https://github.com/gergodrazsdik/weesite/pull/338)
  - Checked 2026-11-18: no change. Checkov's newest is still 3.4.5, pinning asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-23: no change. Checkov's newest, 3.4.7, still pins asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-27, with Checkov 3.4.6 (T-0182): no change. Checkov's newest, 3.4.11, still pins asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-30, with Checkov 3.4.7 (T-0182): no change. 3.4.7 still pins asteval 1.0.6 (the override stays); GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2); grype on an environment installed from the lock finds only that
  - Checked 2026-12-02, with Checkov 3.4.11 (T-0182): no change. 3.4.11 still pins asteval 1.0.6, as does the newest, 3.4.14 (the override stays); GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2); grype on an environment installed from the lock finds only that
  - Checked 2026-12-08, with Checkov 3.4.14 (MT-0003): no change. 3.4.14 still pins asteval 1.0.6 (the override stays); GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2); grype on an environment installed from the lock finds only that; Checkov still scans both roots (51 passed) and writes CycloneDX
  - Checked 2026-12-14 (the deadline): no change. 3.4.14 and the newest, 3.4.15 (due 2026-12-20, MT-0009), still pin asteval 1.0.6 (the override stays); GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2); grype on an environment installed from the lock finds only that; Checkov still scans both roots (51 passed). Next look: with 3.4.15
- [ ] T-0133 Take Microsoft's rebuild of the runtime base image (`aspnet:11.0.0-resolute-chiseled-extra`) once it fixes the Medium findings in libc and OpenSSL that grype reports: Dependabot opens the PR when the digest changes; check it with `grype` before merging
  - Checked 2026-11-16: no rebuild yet (the pinned digest is still the current one, built 2026-11-10). grype finds 8 Medium in libc6 2.43-2ubuntu2.4, 6 of them fixed by Ubuntu in 2.43-2ubuntu2.7, and 5 Medium in OpenSSL 3.5.5-1ubuntu3.7, none fixed yet. The chiseled image has no package manager, so Weesite's build can't patch them. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-18: no rebuild yet (the pinned digest is still the current one, built 2026-11-10) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-23: no rebuild yet (the pinned digest is still the current one, built 2026-11-10) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-24 (T-0176): no rebuild yet (the pinned digest is still the current one) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-12-08: Microsoft's rebuild of 2026-12-02 is on main (Dependabot, 2026-12-05). It has libc6 2.43-2ubuntu2.7, but OpenSSL is still 3.5.5-1ubuntu3.7: grype finds 9 Medium fixed in 3.5.5-1ubuntu3.8, plus Medium without a fix in gcc/libstdc++, libc, ICU and zstd; nothing High or Critical. Patch Tuesday's images weren't out yet. Next look: 2026-12-09
  - Checked 2026-12-12: 11.0.1 (Patch Tuesday, Dependabot's [#691](https://github.com/gergodrazsdik/weesite/pull/691), taken in [#699](https://github.com/gergodrazsdik/weesite/pull/699) with the SDK 11.0.101 in `global.json`) fixes eight High .NET runtime advisories in 11.0.0 and has OpenSSL 3.5.5-1ubuntu3.8; libc6 is still 2.43-2ubuntu2.7, now with a High (CVE-2026-136270, waived: F-0346) and Medium fixed in 2.43-2ubuntu2.8. Next look: when Dependabot proposes a new digest
- [ ] T-0134 Turn off dynamic client registration (`/oauth/register`) in July 2027 (maintainer, 2026-11-15): the MCP specification of 2026-07-28 deprecated it in favour of Client ID Metadata Documents, which Weesite supports; check first which connected apps still register themselves (Connected apps, "registered itself"), and drop `registration_endpoint` from the metadata ([ADR 0007](../adr/0007-mcp-for-editors.md#amendment-2026-11-15-openiddict-looked-at-again-dynamic-registration-deprecated))
- [x] T-0182 Tool updates Dependabot doesn't watch, as they come due (7 days, majors too: T-0181, T-0194); `just tool-updates` says what's due, and the `tool-updates` skill how to take each — closed 2026-12-02 (maintainer): each update due is now an `MT-` item of its own, the open ones MT-0002 to MT-0006
  - [x] Checkov 3.4.11, the lock regenerated: it also takes bc-detect-secrets 1.5.55 and bc-python-hcl2 0.4.5, the versions it pins; cyclonedx-python-lib stays held at 11.12.0. Checkov still scans both roots (51 passed) and writes CycloneDX; it still pins asteval 1.0.6, and grype finds only the known ecdsa advisory (T-0132) — 2026-12-02, [#681](https://github.com/gergodrazsdik/weesite/pull/681)
- [ ] MT-0001 Take ASP.NET Core's fix for `ReadFormAsync` returning null (F-0309) once it ships: [dotnet/aspnetcore#70672](https://github.com/dotnet/aspnetcore/pull/70672), open on 2026-11-29. It comes with the runtime base image (T-0133) if it's backported to 11.0, otherwise with .NET 12; check the PR at each base image update
  - Checked 2026-12-12: the PR is still open, so 11.0.1 doesn't have the fix
- [x] MT-0002 cyclonedx-python-lib 11.13.0 in Checkov's lock from 2026-12-03: drop its hold line in the lock's commands and regenerate it. Took 11.14.0, due since 2026-12-07 — 2026-12-08, [#689](https://github.com/gergodrazsdik/weesite/pull/689)
- [x] MT-0003 Checkov 3.4.12 from 2026-12-07, 3.4.14 from 2026-12-08: regenerate the lock, and check its asteval pin and ecdsa (T-0132). Took 3.4.14 — 2026-12-08, [#689](https://github.com/gergodrazsdik/weesite/pull/689)
- [x] MT-0004 OpenTofu 1.13.11 from 2026-12-07, with `TOFU_SHA256` — 2026-12-08, [#689](https://github.com/gergodrazsdik/weesite/pull/689)
- [x] MT-0005 Mailpit v1.34.1 from 2026-12-07, with its digest — 2026-12-08, [#689](https://github.com/gergodrazsdik/weesite/pull/689)
- [x] MT-0006 typos 1.53.0 from 2026-12-08 — 2026-12-08, [#689](https://github.com/gergodrazsdik/weesite/pull/689)
- [x] MT-0007 hadolint v2.16.1 from 2026-12-14: no new findings on the Containerfile — 2026-12-14, [#703](https://github.com/gergodrazsdik/weesite/pull/703)
- [ ] MT-0008 Mailpit v1.35.0 from 2026-12-18, v1.35.1 from 2026-12-20, with its digest
- [ ] MT-0009 Checkov 3.4.15 from 2026-12-20: regenerate the lock, and check its asteval pin and ecdsa (T-0132)
- [x] MT-0010 just 1.60.0 from 2026-12-27, also in Checkov's lock — 2026-12-27, [#714](https://github.com/gergodrazsdik/weesite/pull/714)
- [x] MT-0011 markdownlint-cli2 0.25.0 from 2026-12-25: no new findings — 2026-12-27, [#714](https://github.com/gergodrazsdik/weesite/pull/714)
- [x] MT-0012 editorconfig-checker v4.1.0 from 2026-12-25: no new findings — 2026-12-27, [#714](https://github.com/gergodrazsdik/weesite/pull/714)
- [x] MT-0013 hadolint v2.17.0 from 2026-12-25: no new findings on the Containerfile — 2026-12-27, [#714](https://github.com/gergodrazsdik/weesite/pull/714)

## Tasks

- [x] T-0241 Release 1.3.0 (maintainer, 2026-12-01): Weesite without its DNS zone (T-0240, ADR 0014); a minor version, as it removes a feature an upgrade must act on — 2026-12-01, `v1.3.0`
  - [x] Releases 1.0.0, 1.1.0 and 1.2.0 marked superseded at the top of their release notes ("Superseded by 1.3.0, the only supported release", SECURITY.md); GitHub has no archived state for a release, and tags stay — 2026-12-01, at the maintainer's word: a quoted line above each one's notes, linking 1.3.0 and SECURITY.md's supported versions
- [x] T-0242 The contact form asks a send without the proof of work to be sent again (maintainer, 2026-12-02): the first keeps nothing and answers 422 without `Retry-After`, with the text kept and a token marked "again"; the second is kept as unverified ([ADR 0011](../adr/0011-visitor-input.md#amendment-2026-12-02-a-send-without-the-proof-is-asked-again)) — 2026-12-02, [#679](https://github.com/gergodrazsdik/weesite/pull/679)
- [ ] T-0243 An IP denylist for what visitors send (maintainer, 2026-12-02): the app downloads a public list such as [ipsum](https://github.com/stamparm/ipsum) daily (a `Visitor:DenyList:*` setting, off by default; strict parsing and a size cap; the last good copy in Blob storage for cold starts; on failure the forms work without it), with a threshold on how many lists an address is on (3 to start). A listed address isn't refused, since VPN, Tor and carrier-NAT readers share them: it gets a harder proof of work, lower hourly limits, and its comments and messages are flagged for moderators (yes or no, never the address). Checked in memory on the visitor posts only (`ClientAddress`), logged as counts. IPv4 only; check the list's licence first
- [x] T-0244 Skills for recurring agent work (maintainer, 2026-12-02), after OpenMeter's `.agents/skills`: `ship` (branch to clean-up, the tracker's PR link in the same PR), `release-prep`, `design` (with ADRs and where each fact goes), `change-steps` (settings, strings, pages, admin, MCP tools, jobs, tables, logs), `visitor-input` and `browser-tests`; the skills move to `.agents/skills/`, which Codex reads too, with `.claude/skills` a link to it — 2026-12-02, [#682](https://github.com/gergodrazsdik/weesite/pull/682)
- [x] T-0245 Code highlighting for Sqnt (maintainer, 2026-12-14): its preliminary Sublime syntax, used as it is (`grammars/sqnt`, MIT); `convert-grammars.py` skips folders without a TextMate source — 2026-12-14, [#702](https://github.com/gergodrazsdik/weesite/pull/702)
- [ ] T-0246 Take Sqnt's syntax from its public repository once [sqnt-lang/sqnt](https://github.com/sqnt-lang/sqnt) is public (maintainer, 2026-12-14): until then, each change is copied in by hand with the commit in `meta.json`

## Findings

- [-] F-0343 1.2's release commit on `main` and `stable` is unsigned (2026-12-01): #670 was merged through GitHub, which wrote it again as `17fa4d8` with a `users.noreply.github.com` committer and no signature, instead of fast-forwarding to the signed head `4996848` as `just merge` does; the tag `v1.2.0` is signed but points at it. The `main` ruleset requires signed commits, so check why GitHub allowed it (a bypass, or the merge button's rebase), and whether to keep the commit or replace it on `main`, `stable` and the tag (maintainer) — kept as it is (maintainer, 2026-12-02)
- [x] F-0344 Code scanning rates the C# analysis low quality (2026-12-08): with `build-mode: none`, 83 % of calls have a known target and 89 % of expressions a known type (thresholds 85 %), because the Razor components don't land in their namespaces and the tests' static `<Using>` reads as a namespace. CodeQL now builds C# (`build-mode: manual`) — 2026-12-08, [#690](https://github.com/gergodrazsdik/weesite/pull/690)
- [x] F-0345 Every C# build fails NuGet's audit (2026-12-12): GHSA-jhxf-6qff-p2jg (.NET denial of service, 2026-12-10) covers `Microsoft.Bcl.Cryptography` 10.0.2, which `Microsoft.IdentityModel.Tokens` 8.19.2 brings in through the OpenIdConnect sign-in; `main` and every open Dependabot PR fail on it. Pinned to 11.0.1 in `Directory.Packages.props` until IdentityModel asks for a fixed version — 2026-12-12, [#699](https://github.com/gergodrazsdik/weesite/pull/699)
- [~] F-0346 The image scan fails on a High in libc6 (2026-12-12): CVE-2026-136270 (2.43-2ubuntu2.7, fixed in 2.43-2ubuntu2.8), in the runtime base image 11.0.0 and in its 11.0.1 build alike, while 11.0.1 fixes eight High .NET runtime advisories. A local privilege escalation through setuid programs, which the chiseled image doesn't have: waived in `.grype.yaml` for that version only (maintainer, 2026-12-12); drop the rule once Microsoft's rebuild has the fixed libc (T-0133) — waived 2026-12-12, [#699](https://github.com/gergodrazsdik/weesite/pull/699)
- [x] F-0347 Every C# build fails NuGet's audit again (2026-12-27): GHSA-r5w3-c3gf-w53h (High, denial of service through `YamlStream.Load`, which Weesite doesn't call) covers YamlDotNet before 18.1.2; both open Dependabot PRs (#708, #712) fail on it. YamlDotNet 18.1.2 — 2026-12-27, [#713](https://github.com/gergodrazsdik/weesite/pull/713)

## Open questions

<!-- questions for the maintainer; ID Q-NNNN -->
