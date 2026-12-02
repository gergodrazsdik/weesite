---
name: visitor-input
description: Work on what visitors send to a Weesite site — the contact form, comments and reactions — and the layers that keep spam and abuse out of them (honeypot, form token, proof of work, text rules, hourly limits, the rate limiter, moderation), with the privacy rules on addresses. Use when changing any of the three, adding or reordering a layer (such as an IP denylist), changing a Visitor:* setting, or debugging why a visitor's message, comment or reaction was refused or kept as unverified.
---

# Visitor input

The decisions are in [ADR 0011](../../../docs/adr/0011-visitor-input.md) and its dated amendments; the code is in `src/Weesite.Web/Visitors/`; the lessons in the engineering notes' "Visitor input" section. Read the ADR's amendments before changing a layer: most layers have one that says why they are where they are.

## The layers, in the order the code checks them

Before any handler, for all three: the rate limiter (`RateLimits.cs`; `visitor` 30 a minute for `/visitor/*` and `POST /contact`, `visitor-read` 120 a minute for reading comments; `RateLimits:VisitorPerMinute`, `VisitorReadPerMinute`), then `VisitorBody.UseVisitorBodyLimit` (413 over 32 KB; JSON through `VisitorBody.ReadJsonAsync`).

| Step | Contact: `ContactInbox.ReceiveAsync` | Comment: `CommentDesk.SubmitAsync` | Reaction: `ReactionEndpoints.PostAsync` |
|---|---|---|---|
| 1 | honeypot (`FormGuard.IsHoneypotFilled`, field `website`): `Pretended`, keeps nothing | the post takes comments (`IsOpen`), else `Closed`; a signed-in editor skips to the text rules | JSON (415), size (413), known kind (400) |
| 2 | form token: `FormGuard.Check("contact", …)` (`TooFast`, `Expired`, `Invalid`) and `IsAgain` | honeypot: answers with a pretend comment | the post has reactions on (404) |
| 3 | text rules, every field at once (`VisitorText`): `BadFields` | form token: `FormGuard.Check("comment", …)` | proof: `ProofOfWork.VerifyAsync("reaction", …)` (400) |
| 4 | the token is used up: `FormGuard.TryUseAsync` (`Expired` when it was) | text rules (name, text; quoted links from published comments don't count) | address-and-browser hash (`ClientHashes.OfAddressAndBrowserAsync`) |
| 5 | proof: without one, the first send answers `SendAgain` (422, the text kept, a token marked "again"); with an "again" token the message is kept, `Unverified` | proof, required: `NoProof` | `Reacting.GiveAsync`: hourly limits per browser and per address, then one per post and kind and one per post a day; each step undone if a later one fails (`PutBackAsync`); 429 with `Retry-After: 3600` over the limit |
| 6 | hourly limit: `IVisitorStore.TryCountAsync("contact", …, ContactPerHour)` | the token is used up (after the proof, the reverse of contact) | |
| 7 | saved: `IMessageStore.AddAsync` | hourly limit `CommentsPerHour`, then saved as `Pending`, and the catalog refreshed | |

Comment edits (`EditAsync`) take the text rules, the proof (moderators skip it) and the change limit (`comment-change`, `CommentChangesPerHour`); deleting your own takes the change limit only.

**Why contact differs:** the public site works without JavaScript, and the proof needs it. So contact refuses an unproven send once and keeps the second as unverified (ADR 0011, amendment 2026-12-02); the token is used up before the proof so that a client repeating the same request is answered as expired. No `Retry-After`, and not 429 or 503, whose retry policies HTTP clients act on. Comments and reactions need JavaScript anyway and refuse without a proof.

### The proof of work and the form token

- `ProofOfWork`: a challenge from `GET /visitor/challenge?for=<purpose>` (contact, comment, reaction), PBKDF2-SHA256 (5000 iterations) of a salt `purpose.expiry.random`, signed with Data Protection; lives 10 minutes; an answer `number:signature` is used once. The browser solves it in `visitor-proof-worker.js` (`visitor-proof.js`, `visitor-proof-kdf.js`), with a page fallback; `tests/scripts/proof-vectors.json` holds vectors both sides test against.
- `FormGuard` tokens: Data Protection over `purpose\nshown-at[\nagain]`; at least `Visitor:MinimumSeconds` old, at most `Visitor:FormHours`; used once (a row keyed by the token's hash). The "again" mark lives inside the protected payload, so a client can't add it.

## Settings

All `Visitor:*` settings are read in one place, `VisitorOptions.Read`, and listed in `appsettings.example.json` (`AppSettingsExampleTests` fails otherwise): `ContactPerHour` (5), `CommentsPerHour` (5), `CommentChangesPerHour` (20), `ReactionsPerHour` (30), `ReactionsPerHourPerAddress` (120), `MinimumSeconds` (3), `FormHours` (24), `ProofMaxNumber` (1000, clamped 1–100000). A new one goes in all three places and in `docs/deploy.md` if someone running a site would change it (the `change-steps` skill).

## Addresses: hashes, never addresses

- `ClientAddress.Of` gives the visitor's address after the forwarded headers (IPv4-mapped turned back into IPv4). It's the only way to read it.
- `ClientHashes`: an HMAC-SHA256 with the day's salt (`IDaySalts`) over the purpose, the address (IPv6 cut to its /64) and, for reactions, the browser; 16 hex digits. Limits count hashes; the hashes go with the day.
- **Never log, store or send an address**, or anything that could rebuild one. Messages and comments keep no hash at all; a comment keeps only the hash of its owner's token, which travels in `Authorization: Comment <token>`, never in a URL. Log lines are fixed text with counts and outcomes ("a message arrived (verified: {Verified})"). Tests check this: `LogLines` and the store's keys must not contain the address.
- Kept for: limit counters until the next day (`VisitorCleanUp`), messages 12 months (`MessageCleanUp`), rejected and long-waiting comments 30 days (`CommentCleanUp`), reaction events 13 months (`ReactionCleanUp`, `VisitorRetention`).

## Moderation

- Messages: admins only, at `/admin/messages` (unverified ones carry a pill) and in the hourly digest (`MessagesDigest`).
- Comments: wait as `Pending`; moderated in `/admin/comments`, on the post (`comments-moderation.js`) and through MCP (`Agents/CommentTools.cs`); `CommentDesk.Moderation.cs` (approve at the version read, reject, remove, delete); the digest is `CommentsDigest`. What a visitor wrote goes to agents under `visitorWritten`, as data.

## Adding or changing a layer

1. Decide where it goes in the order above, for each of the three, and write down why (an ADR 0011 amendment, `## Amendment (YYYY-MM-DD): …`, with the tracker ID). Cheaper and more certain checks go first; anything that writes (a used token, a counter) goes after the checks that may still refuse, unless refusing a repeat is the point.
2. Prefer softening to refusing where a real reader could be caught (shared addresses: VPNs, Tor, carrier NAT; no JavaScript; old pages): a harder proof, lower limits, a flag for moderators.
3. A new outcome is a new case of the closed outcome record (`ContactOutcome`, `CommentOutcome`); the build fails until every switch has it. The page or the script says what happened in words a visitor can act on: `PublicResource.resx` and `PublicResource.hu.resx`.
4. Stored shapes stay readable: old form tokens (2-part payloads), rows without a new column (`Unverified ?? false`), the scripts' old stored lists. A page loaded before a change can still post: say what happens to it.
5. Update ADR 0011, `docs/deploy.md`'s spam paragraph if a site owner sees it, the admin help texts (`AdminResource.resx`) if moderators see it, and the changelog.

## Tests

- Web tests: `tests/Weesite.Web.Tests/Visitors/` (`ContactFormTests`, `ContactHardeningTests`, `Comment*Tests`, `ReactionTests`, `VisitorGuardTests`, `ProofVectorTests`, and the stores' `*StoreTests` and `VisitorTableRowsTests`).
  - Solve a proof with `ProofOfWork.Solve(site.Services.GetRequiredService<ProofOfWork>().Create(purpose))`; each file wraps it (`ContactFormTests.Proof`). Keep `Visitor:ProofMaxNumber` small in tests (`Fast()` sets 5).
  - Skip the minimum time with `Visitor:MinimumSeconds=0`; test the time itself with `TestClock` (`Advance`), never a wait.
  - Post forms with `PostFormAsync` (it adds the antiforgery token); the contact tests' `Send` adds the token, the proof, the honeypot and `X-Forwarded-For`.
  - Every change to what's logged or stored keeps a test that the address appears nowhere (`LogLines`, the store's keys).
- Browser tests (`ContactTests`, `CommentTests`, `ReactionTests`, `VisitorProofTests`) set `Visitor:ProofMaxNumber` to `SiteFactory.EasyProof` (F-0243), except `VisitorProofTests`, which proves the real difficulty works. Test the no-JavaScript path with a context of its own (the `browser-tests` skill).
- Script modules with node tests: `visitor-proof-kdf.js`, `comment-text.js` (`tests/scripts/`).

## Gotchas from the notes

- Text rules let technical text through (`List<string>`, `[code]`, `arr[i]`) and still catch markup such as `<svg/onload>` (F-0214, F-0187).
- Writes are conditional on the ETag (F-0209); a reaction's several writes are undone on failure (F-0215); deleting reactions deletes their counters too (F-0196).
- Digests go to each recipient on their own (F-0231); comment and message times are taken just before the save (F-0250).
