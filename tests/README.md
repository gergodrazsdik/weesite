# tests

The .NET tests use [TUnit](https://tunit.dev/) on Microsoft.Testing.Platform (`just test`); the browser scripts' pure modules have unit tests of their own, on Node's built-in test runner (`just test-js`, part of `just lint-core`).

- `Weesite.Content.Tests`: front matter, slugs and the catalog; the sample site through the file source and, against Azurite (Testcontainers, `[Category("containers")]`: needs Docker or Podman), through the Blob source.
- `Weesite.Search.Tests`: embeddings, hybrid search, the vector store and search quality on the sample site; they need the embedding models (`just model`). The vector store's contract runs against Azurite too (`ContractBlobs`, the Blob half of `ContractStorage`; `[Category("containers")]`).
- `Weesite.Web.Tests`: the app's behaviour end to end in process on `WebApplicationFactory` (pages, admin, editor, MCP, OAuth, feeds and more), reading the sample site from `seed/` (`SiteFactory`). Its folders follow `src/Weesite.Web` (`Admin/`, `Agents/`, `Analytics/`, `Components/`, `Visitors/` and so on; app-wide tests at the root); a large class is split by area into files beside it, such as the `Comment*Tests` files (T-0217). Read-only tests share one app per test session (`SharedSite`), or per class for the editor MCP endpoint (`SharedOAuthSite`); tests that write start their own `SiteFactory`. The tests marked `[Category("containers")]` start Azurite or Mailpit (Testcontainers: needs Docker or Podman).
- `Weesite.Web.EndToEnd`: TUnit.Playwright in Chromium against the real app on a free Kestrel port (`SiteServer`): accessibility-tree snapshots of the page structure, axe checks, keyboard use, pages with JavaScript off, and `Screens`, which writes screenshots to `artifacts/screens/` (`just screens`). Screenshots are for looking at, not compared pixel by pixel: fonts differ between machines and CI. Install Chromium once with `just browsers`.
- `scripts/`: the browser scripts' pure modules with `node --test` and `node:assert`, no packages and no DOM (T-0223): the proof of work's key derivation (`visitor-proof-kdf.js`, against `proof-vectors.json`, which `Weesite.Web.Tests`' `ProofVectorTests` checks the server's keys with too), a comment's text (`comment-text.js`), the Markdown editor's edits and word count (`admin/md-edits.js`), the menu editor's rows (`admin/menu-rows.js`), the theme editor's colours and contrast check (`admin/theme-colours.js`, against `contrast-vectors.json`, which `ContrastVectorTests` checks `ThemePalette` with too) and filling a script's texts (`texts.js`). Each `<module>.test.js` imports the module from `src/Weesite.Web/wwwroot/` as the browser loads it; the root `package.json` says `"type": "module"`, so Node reads the scripts as the ES modules they are.

Helpers live in one place each (T-0216):

- `Shared/`, linked into every test project: `RepoPaths` (the repository's root, `seed/` and `artifacts/`) and the Azurite container.
- `Shared/Web/`, linked into both web test projects: the test sign-in (`TestAuthHandler`, `AddTestSignIn`) and `SiteCopy`, a copy of the sample site to save into.
- `Weesite.Web.Tests/Support/`: the app (`SiteFactory`, `SharedSite`), `OAuthSite` for the editor endpoint and its sign-in, requests as an editor and form posts (`TestRequests`: `Client`, `AdminClient`, `PostFormAsync`, imported in every file), reading forms (`Forms`), `RecordingSender`, `LogLines`, `TestClock`, `WaitingClock` (a fake clock that says when a background loop starts waiting on it), `Eventually` (waits for a condition the app's background work makes true), `ContractStorage` (Azurite for the store contract tests) and the fakes the app needs (`HashEmbedder`, `MmdbWriter`).

Stores with a memory and a Table or Blob implementation have contract tests (T-0218): an abstract `<Store>Contract` class beside the store's other tests holds the cases, and two subclasses with `[InheritsTests]` run them, one against memory and one against Azurite (`[Category("containers")]`, one `ContractStorage` per class, emptied before each test, `[NotInParallel]` within the class). A case says what callers rely on; where the memory store can't do the same, that's a finding, as it's the real store's test double. A case with two writers at once on two replicas, such as the visitor counters' last place, takes the second store from the contract's `Replica`: the same store in memory, another on the same account in storage. A behaviour only one implementation has (rows from older versions, two replicas on one account) is a test of that subclass.

| Layer | Tooling |
|---|---|
| Unit | TUnit; the browser scripts' pure modules with `node --test` (`tests/scripts/`) |
| Integration | TUnit + `WebApplicationFactory` + Azurite |
| End-to-end | TUnit.Playwright against the real app on a free Kestrel port, Chromium |
| Accessibility | `Deque.AxeCore.Playwright`, on every page |
| Visual | `just screens`: screenshots to look at, not compared |

## Coverage

`just coverage` runs every suite with code coverage, the browser tests first and alone as `just test` runs them, and prints the lines and branches covered in each area: each project, and `Weesite.Web` by its top folders (`Admin`, `Agents`, `Analytics`…, its top-level files together). It uses what TUnit already brings, the coverage extension of Microsoft.Testing.Platform, and a script:

- `tests/code-coverage.xml` says what's measured: the app's assemblies, without the test projects and without source generators' code (`*.g.cs`: logging, regexes, JSON, P/Invoke).
- Each suite writes a Cobertura report, `artifacts/test/<project>/debug/weesite.cobertura.xml`; open one in a Cobertura viewer for the lines themselves.
- `scripts/coverage-summary.py` merges them and prints the table. A line counts as covered when any suite ran it. Branches are a lower bound: a report says how many of a line's branches its suite took, not which, so a line gets the most that one suite took.
- Microsoft's merges don't do better: the extension's `merge-coverage` (in every test app; `dotnet test --solution` runs it by itself into `artifacts/test/merged/`) and `dotnet-coverage merge` lose about a fifth of the branches of Cobertura reports, and the binary `.coverage` format keeps none.

The browser scripts are the JavaScript area, a row for the public scripts and one for `admin/`, then the five files with the fewest lines covered. Lines only, from V8's own coverage, without packages:

- **Browser tests:** with `WEESITE_JS_COVERAGE` set to a folder (the recipe sets `artifacts/coverage/js/browser/`), `ScriptCoverage` records Chromium's precise coverage through the CDP `Profiler` domain on every page `Navigation.OpenAsync` loads, and each test writes what its pages ran to a file of its own there. Without the variable it does nothing, so ordinary runs pay nothing. It keeps only the scripts the site under test serves, without `lib/` (the vendored Lit), inline scripts or Playwright's own; the script maps the fingerprinted addresses (`name.<hash>.js`) back to the files in `wwwroot/`.
- **Unit tests:** `NODE_V8_COVERAGE` (into `artifacts/coverage/js/unit/`) has Node write the same format for `just test-js`'s tests.
- A line counts as covered when any character on it ran in either run; blank lines and lines that are only a comment don't count. A script no test loads counts with every line uncovered. V8's block counts aren't branches, so there are no branch figures.
- The counts go with the page, so they're taken after each load, when the test ends (from the pages still open, before TUnit.Playwright closes them), and when a browser context the test makes itself closes: such a context comes from `Browser.NewOwnContextAsync` (`OwnContext`), whose `DisposeAsync` takes its pages' counts first (F-0305). A context made with `Browser.NewContextAsync` and closed by the test loses what ran after its last load. A coverage run launches Chromium without RenderDocument: with it, a page loaded again reports only whether its functions ran, not their blocks, and the figures change from run to run; the script warns when an entry comes like that (F-0307).
- What isn't counted: the visitor proof's worker (a target of its own). The browser tests in CI run against minified scripts, whose offsets don't fit the files: coverage is a local run, and the script warns about a script that doesn't fit.

It runs `dotnet test`, so it runs outside the Claude sandbox, and it needs what the suites need: the model, Chromium and Podman or Docker, and Node for the unit tests' part. It takes as long as `just test`: the browser coverage cost nothing measurable. When a test fails it still prints the table, from the reports the suites wrote, and then fails.

The gotchas and the flaky tests found so far are in the [engineering notes](../docs/engineering-notes.md#tests-and-flaky-tests); the plan they started from is in the [brief](../docs/history/brief.md#testing-and-frontend-verification).
