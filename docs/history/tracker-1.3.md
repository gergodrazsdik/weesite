# Weesite work tracker, from release 1.2 to 1.3

> **Archive, closed at release 1.3 (2026-12-01).** Every task, finding and question from release 1.2 (2026-12-01) to 1.3, as it stood then; it isn't updated any more. Code comments and docs cite its IDs (T-NNNN, F-NNNN, Q-NNNN, MT-NNNN): this is where they're explained. What 1.3 brought is in the [changelog](../../CHANGELOG.md); what was still open moved to the [tracker](../plan/TRACKER.md); before that are the archives [to 1.0](tracker-1.0.md), [to 1.1](tracker-1.1.md) and [to 1.2](tracker-1.2.md).

What's open and next, from release 1.2 on. Agents keep it current; humans skim it. Rules are in [AGENTS.md](../../AGENTS.md#work-tracker); decisions are in the [ADRs](../adr/README.md). The IDs that code comments and docs cite are explained in the archives: from the first commit to 1.0 in [tracker-1.0.md](tracker-1.0.md), from 1.0 to 1.1 in [tracker-1.1.md](tracker-1.1.md), from 1.1 to 1.2 in [tracker-1.2.md](tracker-1.2.md); the lessons are in the [engineering notes](../engineering-notes.md).

Legend: [ ] todo · [~] in progress · [x] done · [-] dropped · [!] blocked/needs a decision

Next free IDs: T-0242, F-0344, Q-0019, MT-0002.

## Now

<!-- the next 3–5 items, in order; agents pick work from here -->

1. Release 1.3.0 (T-0241): the DNS change; the version PR, then the maintainer's release
1. Tool updates as they come due (T-0182): Checkov 3.4.11 from 2026-12-02, cyclonedx-python-lib 11.13.0 from 2026-12-03
1. Waiting: the runtime base image's rebuild (T-0133, next look 2026-12-08), Checkov's dependencies by 2026-12-14 (T-0132), ASP.NET Core's form fix (MT-0001), and dynamic registration off in July 2027 (T-0134)
1. For the maintainer: how 1.2's release commit reached `main` unsigned (F-0343)

## Maintenance

Upkeep rather than new work: package, tool and image updates, recurring checks, and dated deadlines. New items here take `MT-NNNN` IDs (maintainer, 2026-11-29); those from before keep their `T-` IDs.

- [ ] T-0132 Check Checkov's dependencies again, with each Checkov update and by 2026-12-14 at the latest (maintainer, 2026-11-14): whether Checkov still pins asteval 1.0.6 (the lock in `.github/actions/setup-infra-tools/requirements.txt` overrides it to 1.0.9; drop the override once Checkov allows a fixed version), and whether ecdsa has a fixed version for GHSA-wj6h-64fc-37mp (allowed in `dependency-review.yml`; remove the exception then). Regenerate the lock with the commands at its top, run `grype dir:` on an environment installed from it, and check that Checkov still scans `infra/app`
  - Checked 2026-11-16: Checkov's newest, 3.4.5, still pins asteval 1.0.6, so the override stays; no advisory affects asteval 1.0.9. ecdsa still has no fixed version (the lock has the newest, 0.19.2), so the exception stays. Checkov updated to 3.4.3, the newest release two weeks old, with only Checkov moving in the lock — 2026-11-16, [#338](https://github.com/gergodrazsdik/weesite/pull/338)
  - Checked 2026-11-18: no change. Checkov's newest is still 3.4.5, pinning asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-23: no change. Checkov's newest, 3.4.7, still pins asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-27, with Checkov 3.4.6 (T-0182): no change. Checkov's newest, 3.4.11, still pins asteval 1.0.6; GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2)
  - Checked 2026-11-30, with Checkov 3.4.7 (T-0182): no change. 3.4.7 still pins asteval 1.0.6 (the override stays); GHSA-wj6h-64fc-37mp still has no fixed ecdsa version (newest 0.19.2); grype on an environment installed from the lock finds only that
- [ ] T-0133 Take Microsoft's rebuild of the runtime base image (`aspnet:11.0.0-resolute-chiseled-extra`) once it fixes the Medium findings in libc and OpenSSL that grype reports: Dependabot opens the PR when the digest changes; check it with `grype` before merging
  - Checked 2026-11-16: no rebuild yet (the pinned digest is still the current one, built 2026-11-10). grype finds 8 Medium in libc6 2.43-2ubuntu2.4, 6 of them fixed by Ubuntu in 2.43-2ubuntu2.7, and 5 Medium in OpenSSL 3.5.5-1ubuntu3.7, none fixed yet. The chiseled image has no package manager, so Weesite's build can't patch them. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-18: no rebuild yet (the pinned digest is still the current one, built 2026-11-10) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-23: no rebuild yet (the pinned digest is still the current one, built 2026-11-10) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
  - Checked 2026-11-24 (T-0176): no rebuild yet (the pinned digest is still the current one) and no 11.0.1. Next look: after Patch Tuesday, 2026-12-08
- [ ] T-0134 Turn off dynamic client registration (`/oauth/register`) in July 2027 (maintainer, 2026-11-15): the MCP specification of 2026-07-28 deprecated it in favour of Client ID Metadata Documents, which Weesite supports; check first which connected apps still register themselves (Connected apps, "registered itself"), and drop `registration_endpoint` from the metadata ([ADR 0007](../adr/0007-mcp-for-editors.md#amendment-2026-11-15-openiddict-looked-at-again-dynamic-registration-deprecated))
- [ ] T-0182 Tool updates Dependabot doesn't watch, as they come due (7 days, majors too: T-0181, T-0194); `just tool-updates` says what's due, and the `tool-updates` skill how to take each (checked 2026-11-29)
  - [ ] Checkov 3.4.11 from 2026-12-02 (3.4.12 from 2026-12-07), and cyclonedx-python-lib 11.13.0 from 2026-12-03 (drop its line in the lock's commands)
  - [ ] OpenTofu 1.13.11 from 2026-12-07, with `TOFU_SHA256`
  - [ ] Mailpit v1.34.1 from 2026-12-07, with its digest
- [ ] MT-0001 Take ASP.NET Core's fix for `ReadFormAsync` returning null (F-0309) once it ships: [dotnet/aspnetcore#70672](https://github.com/dotnet/aspnetcore/pull/70672), open on 2026-11-29. It comes with the runtime base image (T-0133) if it's backported to 11.0, otherwise with .NET 12; check the PR at each base image update

## Tasks

- [x] T-0240 DNS managed outside Weesite (maintainer, 2026-11-30: first after 1.2): prod's domain served from a zone Weesite doesn't own, which another repository or DNS host manages and fills with the records Weesite asks for, so that other services share the domain and Weesite's apply identity holds no rights on its zone. Weesite's own Azure DNS zone was to stay as a second mode; dropped, because OpenTofu's `removed` blocks can't depend on a variable (maintainer, 2026-12-01; [ADR 0014](../adr/0014-dns-outside-weesite.md)) — 2026-12-01, [#672](https://github.com/gergodrazsdik/weesite/pull/672)
  - [x] An ADR: where the zone lives, the records Weesite needs (the apex A, the `www` CNAME, the two `asuid` TXT), how they reach the zone's owner, and the first setup's order (Weesite, DNS, Weesite again) — 2026-12-01, branch `infra/dns-outside`: ADR 0014
  - [x] `infra/app`: a domain without a zone: no zone or records, the hostnames, certificates and bindings as before; the records it needs as an output and in the apply's job summary — 2026-12-01, branch `infra/dns-outside`: the only mode now; `dns_records` output, shown in the prod apply's summary; `PROD_DNS_RECORDS` no longer read
  - [x] Moving an existing zone out without new name servers: `removed` blocks that keep the zone and its records, and `docs/deploy.md` on importing them elsewhere — 2026-12-01, branch `infra/dns-outside`: `removed.tf` (16 resources on the first deployment's prod), `docs/deploy.md` "Moving the zone out"
  - [x] The maintainer's deployment moves its zone to its own DNS repository (outside this repository): after this branch's prod apply, the zone moves (`az resource move`, no Weesite deploys meanwhile), the DNS repository imports it, then `PROD_DNS_RECORDS` is deleted — 2026-12-01: prod's apply forgot the 16 resources and changed nothing in Azure; the zone moved to the DNS repository's resource group with its name servers and 17 record sets, and that repository imported it; the next `drift` found no changes on test or prod; `PROD_DNS_RECORDS` deleted
- [~] T-0241 Release 1.3.0 (maintainer, 2026-12-01): Weesite without its DNS zone (T-0240, ADR 0014); a minor version, as it removes a feature an upgrade must act on
  - [x] The DNS upgrade scaffolding goes before the release: `infra/app/removed.tf` and `docs/deploy.md`'s "Moving the zone out"; an install from 1.2 with a domain goes through commit `2fb5534` first (the changelog's steps, an ADR 0014 amendment) — 2026-12-01, branch `chore/dns-cleanup`
  - [-] The tool updates due before the version PR: Checkov 3.4.11 from 2026-12-02, cyclonedx-python-lib 11.13.0 from 2026-12-03 (T-0182): released before they were due, at the maintainer's word (2026-12-01); they're CI tools, not in the image, and T-0182 takes them
  - [x] `just version 1.3.0`, then the maintainer's `just merge`, promote and `just release` — 2026-12-01, [#676](https://github.com/gergodrazsdik/weesite/pull/676), released as `v1.3.0` with `stable` moved: version set, the notes start with "Upgrading from 1.2", branch `chore/release-1.3.0`
  - [ ] Releases 1.0.0, 1.1.0 and 1.2.0 marked superseded at the top of their release notes ("Superseded by 1.3.0, the only supported release", SECURITY.md); GitHub has no archived state for a release, and tags stay
  - [x] After 1.3: archive this tracker as `docs/history/tracker-1.3.md` and start a fresh one — 2026-12-01, branch `docs/tracker-1-3-archive`

## Findings

- [!] F-0343 1.2's release commit on `main` and `stable` is unsigned (2026-12-01): #670 was merged through GitHub, which wrote it again as `17fa4d8` with a `users.noreply.github.com` committer and no signature, instead of fast-forwarding to the signed head `4996848` as `just merge` does; the tag `v1.2.0` is signed but points at it. The `main` ruleset requires signed commits, so check why GitHub allowed it (a bypass, or the merge button's rebase), and whether to keep the commit or replace it on `main`, `stable` and the tag (maintainer)

## Open questions

<!-- questions for the maintainer; ID Q-NNNN -->
