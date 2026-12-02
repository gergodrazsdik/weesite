---
name: mcp-test
description: Run the full test suite of Weesite's MCP endpoints (the public /mcp and the editor /mcp/editor with its OAuth sign-in) against test, prod or a URL, through a timed test runner and through Claude Code's own MCP connection, and write a report with every test case, its result and its response time. Use when asked to test, check or smoke-test the MCP endpoints, the OAuth sign-in or the editor tools on a deployed site.
argument-hint: "[test|prod|<https://site>] [drafts|edit|publish|all]"
---

# MCP test suite

Tests both MCP endpoints of a deployed Weesite (ADR 0007, `docs/mcp.md`) and reports each test case with its result and response time. Arguments: the environment (`test` by default, `prod`, or a site URL), and which consent to test (`all` by default: drafts only, drafts and edits, then publishing).

There are two parts, because Claude Code can't time its own tool calls:

- **The runner**, `McpTest.cs` in this folder, a .NET file-based app. It calls both endpoints over HTTP and times every call with a stopwatch. It signs in with its own OAuth client ("Weesite MCP test"), keeps that client and its grant in `~/.cache/weesite-mcp-test/<host>.json` (user-only), and writes the results as JSON.
- **Claude Code's own connection** to `/mcp/editor`: the real client check, read-only.

Run the runner and every network check **outside the sandbox**. It needs the site's host, which isn't on the allowlist, and a loopback listener for the sign-in. Never print, paste or store tokens anywhere else.

## 1. The site

Find the site's address, and use it in every command you give the user. Don't write it into committed files: the repository stays generic.

- `test`: `az containerapp show --resource-group rg-weesite-test --name ca-weesite-web --query properties.configuration.ingress.fqdn -o tsv`, then `https://<that host>`.
- `prod`: `gh variable get PROD_DOMAIN`, then `https://<domain>`. Without a domain, use the same `az` command with `rg-weesite-prod`.
- A URL: use it as given, without a trailing slash.

If `az` isn't signed in, ask the user to run `! az login`, or for the address.

**Prod:** the publishing cycle publishes a test post for a few seconds and changes the feed. On prod, run the drafts part only, unless the user explicitly asks for publishing there. Say so before you start.

## 2. Wake the site

Test scales to zero. After a few idle minutes the first request waits about 40 seconds for a new replica (F-0063), longer than MCP clients wait. Before anything else, poll until the site answers, and tell the user while you wait:

```sh
for i in $(seq 1 36); do s=$(curl -s -o /dev/null -w '%{http_code} %{time_total}' --max-time 10 https://<site>/health); echo "$s"; case "$s" in 200*) break;; esac; sleep 5; done
```

The runner waits too (`--wait`, 180 s by default) and reports the warm-up time as its first test case. `/health` is green before a new replica's Key Vault secrets are in: for up to 30 s after it, `/mcp/editor` and the OAuth endpoints answer 503 with `Retry-After` (T-0192). The runner waits those out and tries again, as it does a 429; a client connecting by hand may need a second try.

## 3. Claude Code's connection

Run `claude mcp list` and look for servers with the URLs `https://<site>/mcp/editor` and `https://<site>/mcp`. Note their names: tools are named `mcp__<name>__<tool>`.

If the editor endpoint isn't registered, give the user the commands with the site filled in, to run with `!`:

```sh
! claude mcp add --transport http weesite-<env> https://<site>/mcp/editor
! claude mcp add --transport http weesite-<env>-public https://<site>/mcp
```

Then tell them to run `/mcp`, pick `weesite-<env>` and choose **Authenticate**. The browser opens the site's sign-in, then the consent page. The tools appear in this session after that. If they don't, ask the user to reconnect the server from `/mcp`.

**Changing the consent** (drafts only, drafts and edits, or drafts, edits and publishing): a reconnect reuses the existing grant and doesn't ask again. Tell the user to:

1. open `https://<site>/admin/profile`, find **Connected apps**, and **Revoke** the Claude Code entry;
2. run `/mcp`, pick the server, and choose **Authenticate**;
3. on the consent page, pick the option you need, then **Allow**.

If a call answers "This app may write drafts only", the grant is drafts only; "This app may edit but not publish", drafts and edits. If `/mcp` says the server needs authentication, the grant was revoked or ended. Follow the same steps.

## 4. The runner: drafts only

Run it in the background, because it waits for the browser:

```sh
mkdir -p artifacts/mcp-test
dotnet run .agents/skills/mcp-test/McpTest.cs -- --site https://<site> --consent drafts --report artifacts/mcp-test/<env>-<yyyyMMdd-HHmm>-drafts.json --open
```

Watch its output. When it prints `CONSENT NEEDED`, give the user the address it printed, word for word. Tell them to sign in as an editor, choose **"Drafts only"**, and click **Allow**.

On WSL the Windows browser reaches the runner's `127.0.0.1` listener through localhost forwarding. If it doesn't, ask the user to open the address in a browser inside WSL.

A cached grant that allows the right thing is used without asking. One that allows something else is revoked by the runner, which then asks for a new consent.

## 5. The runner: drafts and edits

```sh
dotnet run .agents/skills/mcp-test/McpTest.cs -- --site https://<site> --consent edit --report artifacts/mcp-test/<env>-<yyyyMMdd-HHmm>-edit.json --open
```

Tell the user to choose **"Drafts and edits"** this time. The runner checks that `set_status`, `publish_changes` and `schedule_changes` are refused, that `discard_changes` gets past the permission check (refused for having no pending changes, or at a version that can't be theirs), and that `update_item` on a published post gets past it too: it sends a stale version, so the post is never written, and passes only on the version conflict ("Someone saved"). This is safe on prod.

## 6. The runner: publishing, then the token lifecycle

Skip this on prod unless the user asked for it (step 1).

```sh
dotnet run .agents/skills/mcp-test/McpTest.cs -- --site https://<site> --consent publish --lifecycle --report artifacts/mcp-test/<env>-<yyyyMMdd-HHmm>-publish.json --open
```

The runner revokes the previous grant and asks for a new consent. Tell the user to choose **"Drafts, edits and publishing"** this time. Then it runs:

- the publishing cycle on the post `mcp-test-cycle`: scheduled, published, renamed as pending changes (the public post keeps its address, `get_item` gives the changes, `get_item` with `published: true` the published slug, `get_version_diff` from `published` the renamed slug against it, `list_versions` with `changes: true` at least one save, `schedule_changes` scheduling them for tomorrow, which `get_item`'s note then says, and taking the time off again), `publish_changes` refused at an old version and then publishing the new slug (the old address redirects), renamed back as pending changes and discarded with `discard_changes`, renamed back again and published, draft, archived. If a step fails before the end, the runner still renames the post back and archives it at its current version, so nothing stays public;
- the comment cycle (below);
- the token tests, which end its grant on purpose: refresh rotation, the old refresh token again within a minute (a client's retry, answered once), the old one a second time (refused, ending the grant), and the access token stopping. The next run asks for consent again.

With `drafts` or `edit` only, run step 4 or 5 alone, adding `--lifecycle` to it.

Tell the user to untick **"Ask me in the app before anything is published"**, which is ticked by default once publishing is chosen: the runner can't answer the question, so with it every publishing step fails with "this app can't ask you". That option (T-0198) is checked by hand, in a client that supports MCP elicitation: connect it with the option, have it publish a test draft, decline once (nothing changes, the tool says so), then confirm. Do the same with `publish_changes` on a change to a published test post ("Publish the changes to '…' now?").

**Comments** (ADR 0011) run with every consent. All three comment tools need an app allowed to publish (reading comments is for moderating them): with drafts only or drafts and edits, the runner checks that `list_comments`, `moderate_comment` and `delete_comment` are refused. With publishing, it checks that `list_comments` starts with its `note` on visitors' text, then runs a whole cycle on the first published post that takes comments:

- a visitor's comment through the public endpoints (form token, the 3-second minimum, the proof of work), which waits and isn't on the post; `list_comments` lists it with its name and text under `visitorWritten`, not beside the site's fields;
- `moderate_comment` refuses to approve it without the `version` from `list_comments`, then approves it with that version, and the post shows it as escaped text with its link marked `rel="ugc nofollow noopener"`;
- the visitor edits it with the comment's token: the post keeps the approved text, `moderate_comment` rejects the edit; a second edit is refused with the version read before it ("changed since you read it"), then approved with the current one and shown;
- `delete_comment` removes it from the post, and the visitor's token finds nothing.

The cycle needs comments turned on in Site settings; without a post that takes them it's reported as skipped. The comment counts towards this address's limit of 5 comments an hour, so after a few runs in an hour it's refused as `too-many`. On prod the approved comment is public for a few seconds, so it belongs with the publishing run there too.

## 7. Claude Code's tools

With the tools from step 3, and reading only: call `list_items` (limit 5), then `get_item` on the first path, then `list_media` (limit 5), then `list_tags`. Note the time before and after each call (`date +%s.%N`), but call this a wall time with Claude Code's overhead, not a response time.

For the server's own time, read Application Insights for the run's window, if `az` is signed in:

```sh
az monitor app-insights query --app "$(az resource list -g rg-weesite-<env> --resource-type Microsoft.Insights/components --query '[0].name' -o tsv)" -g rg-weesite-<env> --analytics-query "requests | where timestamp > ago(30m) and url has '/mcp' | project timestamp, name, resultCode, duration=round(duration) | order by timestamp asc" --query "tables[0].rows" -o tsv
```

Don't write with Claude Code's connection unless the user asks; the runner covers the writes.

## 8. The report

Read the runner's JSON files and write `artifacts/mcp-test/<env>-<yyyyMMdd-HHmm>.md` (`artifacts/` isn't committed):

- **Summary:** the site (its name from the report, and the address), the date, the consents tested, and passed, failed and total counts. Give the warm-up time separately, and the number of waits for the site's rate limit (`rateLimitWaits`). The runner waits out a 429 and tries again; the editor endpoint allows 300 calls a minute per address and the public one 60 (F-0068).
- **One table per group**, in the runner's order, with the columns Test, Result (✅/❌), Time (ms), HTTP and Detail. Groups: Warm-up, Discovery and sign-in, Public endpoint, Editor reading, Editor drafts, Drafts only, Drafts and edits or Publishing, Comments, Tokens.
- **Claude Code's connection:** the calls from step 7, with their wall times and, where found, the server's times.
- **Slow calls:** every call over 1,000 ms other than the warm-up, the slowest first. On a warm site every call should take well under a second. Treat any slow call as a finding to look into: check Application Insights for the same minute (step 7) to see whether the app or the network took the time.
- **Failures:** each with its detail, and what to check next.
- **Left on the site:** the drafts-only test post `mcp-test-draft` (a draft), `mcp-test-cycle` (archived), and the images `mcp-test.png` and `mcp-test-upload.png`, which keep the same names on every run. Runs reuse them rather than adding more. The user can delete them in `/admin`. The test comment is deleted at the end of its cycle, also when the cycle stops halfway; only if the site can't be reached then is it left under Comments in `/admin`, from "MCP test". The same goes for `mcp-test-cycle`: the runner's output says when its clean-up couldn't archive it, and then the user archives it in `/admin`.

Then show the user the summary, the failures and the slow calls, and give the report's path.

If a failure looks like a bug in Weesite, say so plainly, and offer to add a finding to `docs/plan/TRACKER.md`. Don't change the code from within this skill.
