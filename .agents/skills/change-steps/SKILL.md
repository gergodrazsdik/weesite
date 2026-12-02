---
name: change-steps
description: Step lists for adding the parts Weesite changes most often — an app setting, a UI string, a public page or route, an admin page or endpoint, an MCP tool, a background job or daily clean-up, a Table Storage table, log lines — with every file a complete change touches and the test that fails when one is missed. Use when adding or renaming any of these, or when a test such as AppSettingsExampleTests, ResourceTests, PerformanceTests, AdminAuthorizationTests, McpEditorTests or DailyCleanUpTests fails after a change.
---

# Change steps

What a complete change touches, for the parts that come up again and again. The folder `AGENTS.md` files say the rules; this says the files. Every kind also follows the root `AGENTS.md` (closed outcome records, a test with every behaviour change, a new test file beside the code it tests, the changelog and the tracker in the same PR) and ends with the `ship` skill.

## An app setting

1. Read it by name: `configuration["Area:Name"]` or `GetValue<T>("Area:Name")`, in the area's options reader where it has one (`VisitorOptions.Read` for `Visitor:*`).
2. `src/Weesite.Web/appsettings.example.json`: the setting, its default and a comment saying what it does. `AppSettingsExampleTests.Every_setting_read_in_the_code_is_described` scans the code for the read; a key without `:` or `_` escapes the scan, so add it to the test's hand-written list too. A default held in a constant goes in `The_defaults_in_the_example_match_the_code`.
3. A **secret**: never in the example or the code; in the environment's Key Vault (`--` for `:`). Whatever reads it waits for the secrets: its request path in `SecretsGate.Paths` (`BackgroundSecrets.cs`) and `BackgroundSecretsTests.These_paths_wait`, or `await WhenLoadedAsync`; a background service skips a tick on `SecretsUnavailableException` (T-0192). Say in `docs/deploy.md` how it's stored.
4. A **deployment value** (differs per site): `docs/deploy.md#app-settings`; the maintainer sets it in the environment's `APP_SETTINGS_*` variable (`__` for `:`), which becomes `var.app_settings` (`infra/app/variables.tf`). Never a deployment's value as a default in code.
5. There's no options validation at start: clamp or fall back where it's read, as `ProofMaxNumber` is.

## A UI string

1. Public text: `Resources/PublicResource.resx` **and** `PublicResource.hu.resx`; admin text: `AdminResource.resx` (English only). Components inject `IStringLocalizer<PublicResource>` (or `AdminResource`) as `T` and use `T["Key"]`.
2. `ResourceTests.A_translation_has_every_public_key_with_the_same_placeholders` fails when the Hungarian file misses a key or a `{0}`; `Every_key_a_component_uses_is_in_its_resource_file` fails on an unknown key, but only sees literal `T["Key"]`, not built names.
3. A script's text: the page writes it on the element the script enhances (`data-name="@T["Key"]"`), the script reads it from there and fills `{0}` with `texts.js`'s `fill` (T-0222). Admin scripts: add the element and its attributes to `AdminScriptTextsTests.Hosts()`.
4. Counts need a form per number where the language has them, and a separator between a count and its label for screen readers (T-0123).

## A public page or route

1. The first path segment goes in `Slugs.Reserved` (`src/Weesite.Content/Slugs.cs`; `ReservedForPosts` for `/blog/<x>`), so content can't shadow it. `PerformanceTests.Every_route_and_static_folder_is_reserved_from_pages` fails otherwise.
2. Caching: anonymous GETs are cached per theme and content version. A path that must not be: `Performance.PublicResponsePolicy.Uncached`; one whose views don't count: `PageViewRecorder.SkippedPrefixes`; both must be reserved (`Every_path_left_out_of_the_cache_or_the_count_is_reserved_from_pages`). A form's antiforgery token makes the answer uncacheable by itself.
3. A GET endpoint is mapped with `MapGetAndHead` (F-0171) and listed in `HeadRequestTests.Head_answers_like_get`.
4. No inline scripts or styles; scripts through `<ModuleScript Src="…" />`. It works without JavaScript; a form posts in its `EditForm`'s `OnSubmit` (F-0046).
5. In the sitemap if it's a site-wide page (`Seo/CrawlerEndpoints.cs`, `SeoTests`).
6. Browser tests (the `browser-tests` skill): the page in `AccessibilityTests.PublicPages`, `Screens.Pages()`, an `[Arguments]` line in `PageTests.Page_has_no_csp_violations`, and a no-JavaScript case if it has a form. `just screens`, and look.

## An admin page or endpoint

1. An endpoint is mapped in the group `AdminEndpoints.MapAdmin` builds (editors), with a path relative to it; `.RequireAuthorization(EditorClaims.AdminPolicy)` for admins only. A page in `Components/Pages/Admin/` has `@attribute [Authorize(...)]`; `[AllowAnonymous]` only for signing in and out. `AdminAuthorizationTests.Every_admin_endpoint_requires_sign_in_but_signing_in` checks both.
2. Scripts: ES modules in `wwwroot/admin/`, components named `ws-…`, written with Lit in the light DOM (Q-0010; nothing checks this, so review it). Loaded with `<ModuleScript>`, importing neighbours as `./x.js` and Lit as `lit` (`ModuleMapTests`). Use the shared modules (`stored.js`, `status.js`, `clipboard.js`, `dialog.js`, `texts.js`, `admin/leave-check.js` for unsaved changes, `admin/text-input.js`, `admin/dialog-controller.js`).
3. Logic without the DOM in a module of its own with `tests/scripts/<module>.test.js` (`just test-js`).
4. The page in `AccessibilityTests.AdminPages`, `Screens.AdminPages()`, and the sidebar in `AdminShellTests` if it has an entry.

## An MCP tool

1. `[McpServerTool(Name = …)]` with honest `ReadOnly`/`Destructive`/`Idempotent` hints: editor tools in `Agents/EditorTools*.cs` or `CommentTools.cs`, public ones in `ContentTools.cs`.
2. The consent level is the guard, checked in the tool (`EditorTools.Changes.cs` shows how; F-0070): drafts only, edits, publishing. Publishing asks first through elicitation (T-0198). Visitor text goes out under `visitorWritten`. Saves go through `ContentEditor.SaveAsync` at the version read, `SaveMode.Pending` for public items (ADR 0013).
3. Then, all in the same PR:
   - `docs/mcp.md`: the tool table, and the "ask before publishing" list if it writes;
   - the server instructions (`Agents/AgentIdentity.cs`);
   - the tool-list tests: `McpEditorTests.An_admin_gets_the_editor_tools_only` (names, read-only and destructive sets) or `McpTests.Lists_the_three_read_only_tools`;
   - `Skills/weesite-editor/SKILL.md` if the tool belongs in it (`McpSkillsTests.Every_tool_the_skill_names_is_an_editor_tool`);
   - the `mcp-test` skill's cases and `McpTest.cs`'s expected tool names;
   - the changelog.

## A background job or daily clean-up

1. A daily job derives from `DailyCleanUp`: its own `FirstRun` (one to three minutes after a start, not the same as another's), `What`, `RunOnceAsync`. Every replica runs it, so a repeat must be harmless (F-0253, F-0272). Add its name to `DailyCleanUpTests`' list.
2. Another `BackgroundService` catches everything but its own cancellation (an exception stops the host: F-0208, F-0230) and skips a tick on `SecretsUnavailableException`.
3. Lines from startup work log on `ApplicationStarted`; a command's hosted services go in `Program.cs` (T-0212, `StartupLogTests`).
4. It takes `TimeProvider`; tests move a `TestClock` (or `FakeTimeProvider`) and wait with `Eventually.TrueAsync`, never sleep (F-0265, T-0219).

## A Table Storage table

1. The store gets its client from the table service by name; deletes and write IDs go through `TableRows` (F-0215, F-0221); writes are conditional on the ETag (F-0209); readers give a missing column its default, so old rows still read.
2. Tests: an abstract `<Store>Contract` class with `[InheritsTests]` subclasses for the memory store and Azurite (`ContractStorage`, `[Category("containers")]`, `[NotInParallel]`), as `Visitors/CommentStoreTests.cs` does (T-0218).
3. Infrastructure: the table in `infra/app/storage.tf` (`app_created_tables` when the app creates it); a table anonymous visitors write to goes in the audit filter in `infra/app/diagnostics.tf` (F-0239). `just infra`.
4. Does a site reset clear it? `SiteResetTests`.

## Log lines

- `[LoggerMessage]` source-generated methods, no direct `Log*()` calls; fixed text with named values.
- Never an address, a secret, a token or a secret-bearing URL (F-0318, F-0254); counts and outcomes instead. In visitor code, a test checks (the `visitor-input` skill).
