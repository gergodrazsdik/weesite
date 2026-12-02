---
name: browser-tests
description: Write, run and debug Weesite's browser tests (tests/Weesite.Web.EndToEnd, TUnit.Playwright on Chromium) — which site a test class gets, signing in as an editor, no-JavaScript and other contexts, role and label locators, the accessibility (axe) and CSP checks, screenshots with just screens, and the timing rules that keep them from flaking. Use when adding or changing a browser test, adding a page to the accessibility or screenshot lists, after a UI change, or when a browser test fails or flakes.
---

# Browser tests

The rules are in [tests/AGENTS.md](../../../tests/AGENTS.md); the history of each in the engineering notes' "Tests and flaky tests" and "Accessibility" sections; what the accessibility tests cover in `docs/accessibility.md`. This skill is how to write one. Test the behaviour a visitor or editor sees here; logic without a page belongs in the web tests (`tests/Weesite.Web.Tests`) or a script module's node test.

## Which site a class gets

A class is `internal sealed class <Area>Tests(<Site> site) : PageTest` (TUnit.Playwright gives `Page` and `Expect`; `BrowserTest` when every test makes its own context, as `Screens` and `NoScriptTests` do). Addresses come from `site.At("/path")`.

| The tests | Site |
|---|---|
| only read | the shared `SiteServer`: `[ClassDataSource<SiteServer>(Shared = SharedType.PerTestSession)]`, with the seed's posts, views, reactions, comments and messages |
| write (save, publish, moderate) | a keyed one of their own, so the shared seed stays as the screens and snapshots expect (F-0071): `[ClassDataSource<SiteServer>(Shared = SharedType.Keyed, Key = "<area>")]` |
| need other settings | a wrapper of their own like `ContactSite`, `CommentSite`, `ReactionSite`, `HungarianSite`: an `IAsyncInitializer, IAsyncDisposable` around `new SiteFactory(settings)`, with `Shared = SharedType.PerClass` and accessors for what the tests check (`site.Messages`, `site.Comments`) |

`SiteFactory` runs the app on Kestrel (port 0) over a copy of `seed/`, with test sign-in. A site whose forms are sent sets `Visitor:ProofMaxNumber` to `SiteFactory.EasyProof`, so the proof of work can't hold the test up (F-0243).

## Contexts: editors, no JavaScript, sizes

- **An editor:** the header `X-Test-Role: Admin` (or `Author`). For a whole class, `[Before(Test)] public async Task SignIn() => await Page.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { ["X-Test-Role"] = "Admin" });`.
- **Anything else** (a second person, no JavaScript, another viewport or colour scheme): a context of the test's own, always through `NewOwnContextAsync`, never `Browser.NewContextAsync`, so script coverage keeps what ran after the context's last load (F-0305):

```csharp
await using var context = await Browser.NewOwnContextAsync(new() { JavaScriptEnabled = false });
var page = await context.NewPageAsync();
await page.OpenAsync(site.At("/contact"));
```

- Sizes and media: `Page.SetViewportSizeAsync(390, 844)`; `Page.EmulateMediaAsync(new() { ColorScheme = ColorScheme.Dark })`, `ReducedMotion = ReducedMotion.Reduce`, `Media = Media.Print`; or the same in the context's options.
- Clipboard tests grant `clipboard-read` and `clipboard-write` on the context (F-0041).

## Writing the test

```csharp
[Test]
public async Task Without_javascript_a_message_is_sent_on_the_second_press_but_unverified()
{
    await using var context = await Browser.NewOwnContextAsync(new() { JavaScriptEnabled = false });
    var page = await context.NewPageAsync();
    await page.OpenAsync(site.At("/contact"));

    await page.GetByLabel("Your name").FillAsync("Plain Sender");
    await page.GetByRole(AriaRole.Button, new() { Name = "Send" }).ClickAsync();
    await Expect(page.GetByRole(AriaRole.Alert)).ToContainTextAsync("press Send again");
    // ...
    await Assert.That(site.Messages.Single(m => m.Name == "Plain Sender").Unverified).IsTrue();
}
```

- **Names** say the behaviour, as a sentence with underscores.
- **Loads** go through `Page.OpenAsync(url)` and `ReopenAsync()` (`Navigation.cs`), never `GotoAsync`: they retry the navigations Chromium drops on CI (F-0037, F-0118).
- **Locators** by role and label (`GetByRole`, `GetByLabel` with `Exact` where names overlap, scoped to a form or region by its name), so a missing accessible name fails the test. CSS only for a component's own hook (`ws-comments [data-status]`).
- **Assertions** are Playwright's web-first ones (`Expect(...).ToBeVisibleAsync`, `ToHaveTextAsync`, `ToBeFocusedAsync`, `ToHaveAttributeAsync`, `ToHaveAccessibleDescriptionAsync`, `ToMatchAriaSnapshotAsync`), which wait; what the server kept is checked with TUnit's `await Assert.That(...)` afterwards.
- **Addresses:** `await Expect(Page).ToHaveURLAsync(site.At("/x"))`, never `WaitForURLAsync`, which waits for the load event (F-0104). A regex here runs as JavaScript's: say so if it needs JavaScript-only features (F-0280).
- **No waiting by time:** no sleeps, no loops of your own, no waiting for load or NetworkIdle after a click (F-0104, F-0243). Wait for what the page shows.
- **Scripts run after the server's HTML is there.** Before typing into something a script sets up, wait for its effect (focus, an attribute) (F-0308); after `ToHaveURLAsync`, don't leave the page before the script has done what it's for, or it's cancelled (F-0185).
- **Slow server work** (uploads, re-indexing) gets a longer timeout on that assertion only, as a named constant (`UploadTimeout` in `EditorTests`).
- **CSP:** `await Page.WatchCspAsync()` before the load, `await Assert.That(await Page.CspViolationsAsync()).IsEmpty()` at the end (`Csp.cs`).
- Write the test, run it once, and look at what the page actually says before pinning a text: the strings are in `Resources/*.resx`.

## Accessibility

- `AccessibilityTests` runs axe (WCAG 2.0–2.2 A and AA, plus best practice) on every page in its `PublicPages` (320 and 1280 wide, light and dark) and `AdminPages` lists, the 640 px reflow cases, and checks sideways overflow, 24 px targets, visible focus, keyboard traps and reduced motion. **A new page goes in one of those lists.**
- A state only a test reaches (an error shown, a dialog open) is checked where it happens: `await Page.Locator("#comments").RunAxe(WcagAa)` with the same options (copied in `ContactTests`, `CommentTests`), and the violations asserted empty.

## Screens

- `just screens` runs the `Screens` class: full-page shots into `artifacts/screens/<name>-<390|1280>-<light|dark>.png`. A new page goes in `Pages()`, `AdminPages()` or `NoScriptPages()`; `CapturePrinted` for print.
- A shot waits for the scripted parts to settle (`CaptureAsync`). Shots are for looking at, never compared pixel by pixel (F-0017): after a UI change, open the ones it touches and say what you checked.
- Some tests write extra shots of states the lists can't reach (`comments-…`, `share-…`).

## Running

- One class: `dotnet test --project tests/Weesite.Web.EndToEnd -- --treenode-filter "/*/*/<Class>/*"`; one test: `"/*/*/<Class>/<Method>"`. All: `dotnet test --project tests/Weesite.Web.EndToEnd`, on its own, never alongside the other test projects (the containers they start change the network: F-0043, F-0244).
- **Claude sandbox:** `dotnet test` runs as its own call, outside it; not through `just` or a pipe.
- Chromium: `just browsers` installs the build Playwright's version needs. `HEADED=1` shows the browser.
- Coverage of the scripts: `just coverage` (sets `WEESITE_JS_COVERAGE`).

## When one fails or flakes

- There are no traces or failure screenshots: the assertion's message is the diagnosis. Write messages that say what was expected and what was there (the axe list, the overflowing elements).
- On CI, the `browser (minified)` job uploads `artifacts/test/` and `artifacts/screens/` as `test-results-minified`.
- Before calling it flaky, check the list above: a load not through `OpenAsync`, a wait for load or a URL, a script not yet run, a shared site written to, wall-clock time. A null reference from `FormFeature.ReadFormAsync` in the logs is ASP.NET Core's race, not the test (F-0309, MT-0001).
- Record a new flake's cause in the tracker as a finding and, once understood, in the engineering notes.
