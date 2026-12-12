using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using TUnit.Playwright;
using Weesite.Content;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// The admin in a real browser, signed in as an admin: here the editor (ws-md-editor) and its
/// accessibility, the other areas in the EditorTests files beside it (T-0217). These tests publish
/// posts, import a backup and change the settings, so they get a site of their own: the other tests
/// and the screenshots expect the seed as it is (F-0071).
/// </summary>
[ClassDataSource<SiteServer>(Shared = SharedType.Keyed, Key = "editor")]
internal sealed partial class EditorTests(SiteServer site) : PageTest
{
    // An upload answers once the content has reloaded (the media index and every page rendered
    // again), which on a busy 2-core CI runner can take longer than Playwright's 5 s default.
    private const float UploadTimeout = 30_000;

    // The bots the analytics tests added to the shared site, taken back after each test.
    private readonly List<string> _bots = [];

    [Before(Test)]
    public async Task SignInAsAdmin() =>
        await Page.SetExtraHTTPHeadersAsync(new Dictionary<string, string> { ["X-Test-Role"] = "Admin" });

    [Test]
    public async Task A_save_made_elsewhere_shows_before_saving_and_says_whether_saving_would_conflict()
    {
        // T-0141: an app saves the post while it's open in the editor.
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var draft = new ContentDraft { Title = "Open in two places", Slug = "open-in-two-places", Date = new DateOnly(2026, 11, 18), Status = ContentStatus.Draft, Body = "The first text." };
        var created = (ContentSaved)await editor.SaveAsync(null, draft, null, CancellationToken.None);
        await Page.OpenAsync(site.At($"/admin/edit?path={Uri.EscapeDataString(created.Path)}"));
        await editor.SaveAsync(created.Path, draft with { Body = "Changed by an app." }, created.ETag, CancellationToken.None);

        // The page asks every 30 s, and when it's focused again.
        await Page.EvaluateAsync("() => window.dispatchEvent(new Event('focus'))");
        var notice = Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Someone saved this since you opened it" });
        await Expect(notice.GetByRole(AriaRole.Link, new() { Name = "Load the saved version" })).ToBeVisibleAsync();

        await Page.GetByLabel("Text (Markdown)").FillAsync("My own edit.");
        await Expect(notice).ToContainTextAsync("you have unsaved changes: saving will show the conflict");
        await Expect(notice.GetByRole(AriaRole.Link, new() { Name = "Open the saved version (opens in a new tab)" })).ToBeVisibleAsync();
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    // One update of the analytics page on its clock, done: answered and handled. The script marks
    // an update (data-refreshing) as it starts, before it waits for anything, so once the clock has
    // moved it's either marked or done. A tick while the previous update was still on its way was
    // skipped, and its answer could take longer than an assertion's 5 s on a busy runner (F-0243).
    private async Task RefreshOnceAsync()
    {
        await Page.Clock.RunForAsync(31_000);
        await Expect(Page.Locator(".analytics-refresh[data-refreshing]")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
    }

    // A bot's view of the home page, for the analytics tests; taken back once the test is done,
    // as the site is shared with other tests (F-0228).
    private async Task AddBotAsync(string name)
    {
        _bots.Add(name);
        await site.Services.GetRequiredService<Weesite.Web.Analytics.MemoryPageViewStore>().AddAsync(
            [new Weesite.Web.Analytics.PageView(DateTimeOffset.UtcNow, "/", null, Weesite.Web.Analytics.ClientKind.Bot, name, "bot-" + name)], CancellationToken.None);
    }

    [After(Test)]
    public void RemoveBots()
    {
        var names = _bots.ToHashSet(StringComparer.Ordinal);
        if (names.Count > 0)
        {
            site.Services.GetRequiredService<Weesite.Web.Analytics.MemoryPageViewStore>().RemoveWhere(v => v.Client is { } client && names.Contains(client));
        }
    }

    [Test]
    public async Task Split_view_panes_scroll_together()
    {
        // F-0180: side by side, each pane scrolls on its own and the other follows, lined up by the
        // blocks' source lines; images make the preview longer than the text.
        await Page.SetViewportSizeAsync(1600, 800);
        await Page.OpenAsync(site.At("/admin/new/post"));
        List<string> lines = [];
        for (var i = 1; i <= 40; i++)
        {
            lines.AddRange([$"## Section {i}", "", $"The text of section {i}.", ""]);
            if (i % 4 == 0)
            {
                lines.AddRange(["![A](/media/b368a21f9e93-sample.png)", ""]);
            }
        }

        var body = Page.GetByLabel("Text (Markdown)");
        await body.FillAsync(string.Join('\n', lines));
        var preview = Page.GetByRole(AriaRole.Region, new() { Name = "Live preview" });
        await Expect(preview.GetByRole(AriaRole.Heading, new() { Name = "Section 40" })).ToBeAttachedAsync();
        await Expect(preview).ToHaveAttributeAsync("tabindex", "0");

        // Where a source line starts in the textarea: its lines here are short, so none wraps.
        await Assert.That(await body.EvaluateAsync<bool>("t => t.scrollHeight <= parseFloat(getComputedStyle(t).lineHeight) * (t.value.split('\\n').length + 1) + parseFloat(getComputedStyle(t).paddingTop) + parseFloat(getComputedStyle(t).paddingBottom)")).IsTrue();
        int LineOf(string text) => lines.IndexOf(text) + 1;
        const string LineTop = """
            ([t, line]) => {
                const style = getComputedStyle(t);
                return parseFloat(style.paddingTop) + (line - 1) * parseFloat(style.lineHeight);
            }
            """;
        const string HeadingAtTop = """
            ([p, name]) => {
                const h = [...p.querySelectorAll('h2')].find(e => e.textContent === name);
                return Math.abs(h.getBoundingClientRect().top - p.getBoundingClientRect().top - p.clientTop) <= 3;
            }
            """;

        // The text scrolled to a heading's line: the preview shows that heading at its top.
        await body.EvaluateAsync("(t, top) => t.scrollTop = top", await body.EvaluateAsync<double>($"t => ({LineTop})([t, {LineOf("## Section 25")}])"));
        await Page.WaitForFunctionAsync($"p => ({HeadingAtTop})([p, 'Section 25'])", await preview.ElementHandleAsync());

        // The preview scrolled to a heading: the text follows to that heading's line.
        await preview.EvaluateAsync("""
            p => {
                const h = [...p.querySelectorAll('h2')].find(e => e.textContent === 'Section 10');
                p.scrollTop += h.getBoundingClientRect().top - p.getBoundingClientRect().top - p.clientTop;
            }
            """);
        var expected = await body.EvaluateAsync<double>($"t => ({LineTop})([t, {LineOf("## Section 10")}])");
        await Page.WaitForFunctionAsync($"t => Math.abs(t.scrollTop - {expected.ToString(System.Globalization.CultureInfo.InvariantCulture)}) <= 3", await body.ElementHandleAsync());

        // At the end of the text, the preview is at its end too.
        await body.EvaluateAsync("t => t.scrollTop = t.scrollHeight");
        await Page.WaitForFunctionAsync("p => p.scrollTop >= p.scrollHeight - p.clientHeight - 1", await preview.ElementHandleAsync());
    }

    [Test]
    public async Task The_wheel_over_a_split_pane_scrolls_the_page_once_the_pane_cannot()
    {
        // F-0183: a pane with nothing to scroll, or at its end, passes the wheel on to the page,
        // as any scrolling box does; the panes are the largest part of the page.
        await Page.SetViewportSizeAsync(2000, 1000);
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fplain-text-files-and-the-jars-at-pompeii.md"));
        var body = Page.GetByLabel("Text (Markdown)");
        var preview = Page.GetByRole(AriaRole.Region, new() { Name = "Live preview" });
        await Expect(preview.GetByRole(AriaRole.Heading, new() { Name = "Simple containers last" })).ToBeAttachedAsync();
        await Assert.That(await body.EvaluateAsync<bool>("t => t.scrollHeight <= t.clientHeight")).IsTrue();

        // The text fits its pane: the wheel over it scrolls the page.
        await Page.EvaluateAsync("() => window.scrollTo(0, 0)");
        var text = (await body.BoundingBoxAsync())!;
        await Page.Mouse.MoveAsync(text.X + (text.Width / 2), text.Y + 40);
        await Page.Mouse.WheelAsync(0, 200);
        await Page.WaitForFunctionAsync("() => window.scrollY > 0");

        // The preview at its end: the wheel over it scrolls the page further. Setting scrollTop can
        // stop a fraction short of the end, which the first wheel takes; each wheel is a gesture
        // of its own, as a person's would be.
        await Page.WaitForFunctionAsync("p => [...p.querySelectorAll('img')].every(i => i.complete)", await preview.ElementHandleAsync());
        await Page.EvaluateAsync("() => window.scrollTo(0, 0)");
        await preview.EvaluateAsync("p => p.scrollTop = p.scrollHeight");
        var rendered = (await preview.BoundingBoxAsync())!;
        await Page.Mouse.MoveAsync(rendered.X + (rendered.Width / 2), rendered.Y + 40);
        var scrolled = false;
        for (var attempt = 0; attempt < 5 && !scrolled; attempt++)
        {
            await Page.Mouse.WheelAsync(0, 200);
            try
            {
                await Page.WaitForFunctionAsync("() => window.scrollY > 0", null, new() { Timeout = 2_000 });
                scrolled = true;
            }
            catch (TimeoutException)
            {
            }
        }

        await Assert.That(scrolled).IsTrue();
        await Assert.That(await preview.EvaluateAsync<bool>("p => p.scrollTop >= p.scrollHeight - p.clientHeight - 1")).IsTrue();
    }

    [Test]
    public async Task Toolbar_formats_the_selection_and_the_live_preview_renders_it()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");

        await body.FillAsync("plain word");
        await body.EvaluateAsync("t => t.setSelectionRange(6, 10)");
        await Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" }).GetByRole(AriaRole.Button, new() { Name = "Bold" }).ClickAsync();

        await Expect(body).ToHaveValueAsync("plain **word**");
        await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Live preview" }).Locator("strong")).ToHaveTextAsync("word");

        // Pressed again, Bold takes its marks off (F-0091 L3).
        var toolbar = Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" });
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "Bold" }).ClickAsync();
        await Expect(body).ToHaveValueAsync("plain word");
        await body.EvaluateAsync("t => t.setSelectionRange(0, 5)");
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "Italic" }).ClickAsync();
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "Italic" }).ClickAsync();
        await Expect(body).ToHaveValueAsync("plain word");

        // A link around chosen text selects the address, the part left to type.
        await body.EvaluateAsync("t => t.setSelectionRange(6, 10)");
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "Link" }).ClickAsync();
        await Expect(body).ToHaveValueAsync("plain [word](https://)");
        await Assert.That(await body.EvaluateAsync<string>("t => t.value.slice(t.selectionStart, t.selectionEnd)")).IsEqualTo("https://");
    }

    [Test]
    public async Task Enter_continues_a_list_ends_it_on_an_empty_item_and_ctrl_z_takes_it_back()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");

        // T-0239: Enter after an item starts the next, Enter on an empty one ends the list.
        await body.FocusAsync();
        await Page.Keyboard.TypeAsync("- one");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(body).ToHaveValueAsync("- one\n- ");
        await Page.Keyboard.TypeAsync("two");
        await Page.Keyboard.PressAsync("Enter");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(body).ToHaveValueAsync("- one\n- two\n\n");

        // Each is one step back with Ctrl+Z, as typing is.
        await Page.Keyboard.PressAsync("Control+z");
        await Expect(body).ToHaveValueAsync("- one\n- two\n- ");
        await Page.Keyboard.PressAsync("Control+z");
        await Expect(body).ToHaveValueAsync("- one\n- two");

        // Numbers count up; Shift+Enter is a plain new line.
        await body.FillAsync("1. first");
        await Page.Keyboard.PressAsync("End");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(body).ToHaveValueAsync("1. first\n2. ");
        await Page.Keyboard.PressAsync("Shift+Enter");
        await Expect(body).ToHaveValueAsync("1. first\n2. \n");

        // A toolbar edit is one step back too.
        await body.FillAsync("plain word");
        await body.EvaluateAsync("t => t.setSelectionRange(6, 10)");
        await Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" }).GetByRole(AriaRole.Button, new() { Name = "Bold" }).ClickAsync();
        await Expect(body).ToHaveValueAsync("plain **word**");
        await Page.Keyboard.PressAsync("Control+z");
        await Expect(body).ToHaveValueAsync("plain word");
    }

    [Test]
    public async Task The_top_bar_counts_words_as_they_are_typed()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var stats = Page.Locator(".editor-top #body-stats");

        // F-0128: beside the saved time, before View; kept current as the text changes.
        // U-45: no reading time for an empty text.
        await Expect(stats).ToHaveTextAsync("no words yet");
        await Page.GetByLabel("Text (Markdown)").FillAsync(string.Join(' ', Enumerable.Repeat("word", 300)));
        await Expect(stats).ToHaveTextAsync("300 words · 2 min read");
        await Expect(Page.Locator(".md-foot")).Not.ToContainTextAsync("words");
        await Page.GetByLabel("Text (Markdown)").FillAsync("");
        await Expect(stats).ToHaveTextAsync("no words yet");

        // F-0181: counted as the site counts, so markup isn't words.
        await Page.GetByLabel("Text (Markdown)").FillAsync("## Setup\n\n- one\n- two\n\n| a | b |\n| - | - |\n| c | d |");
        await Expect(stats).ToHaveTextAsync("7 words · 1 min read");

        // A stored post shows its count as the server rendered it, too.
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"));
        await Expect(stats).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^[1-9]\d* words · \d+ min read$"));

        // F-0224: when no preview brings the count (offline, refused), the page counts the same way.
        await Page.RouteAsync("**/admin/preview", route => route.AbortAsync());
        await Page.GetByLabel("Text (Markdown)").FillAsync("## Offline\n\n- one *two*\n\n[a link](https://example.org/)");
        await Expect(stats).ToHaveTextAsync("5 words · 1 min read");
    }

    [Test]
    public async Task Control_s_doesnt_save_behind_an_open_dialog()
    {
        // F-0224: the media picker is a modal dialog outside the form.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Behind a dialog");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await Expect(dialog).ToBeVisibleAsync();

        await Page.Keyboard.PressAsync("Control+s");
        await Expect(dialog).ToBeVisibleAsync();
        await Assert.That(Page.Url).EndsWith("/admin/new/post");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await Page.Keyboard.PressAsync("Control+s");
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F"));
    }

    [Test]
    public async Task The_toolbar_is_one_tab_stop_with_arrow_keys()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var toolbar = Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" });

        // F-0091 L27: one button takes Tab; the arrows, Home and End move along.
        await Assert.That(await toolbar.EvaluateAsync<int>("t => [...t.querySelectorAll('button')].filter(b => b.tabIndex === 0).length")).IsEqualTo(1);
        await toolbar.GetByRole(AriaRole.Button, new() { Name = "Bold" }).FocusAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(toolbar.GetByRole(AriaRole.Button, new() { Name = "Italic" })).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("End");
        await Expect(toolbar.GetByRole(AriaRole.Button, new() { Name = "Table" })).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(toolbar.GetByRole(AriaRole.Button, new() { Name = "Bold" })).ToBeFocusedAsync();
    }

    [Test]
    public async Task Toolbar_adds_numbered_and_task_lists_rules_and_tables()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");
        var toolbar = Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" });
        Task Press(string name) => toolbar.GetByRole(AriaRole.Button, new() { Name = name, Exact = true }).ClickAsync();

        await body.FillAsync("first\nsecond");
        await body.EvaluateAsync("t => t.setSelectionRange(0, t.value.length)");
        await Press("Numbered list");
        await Expect(body).ToHaveValueAsync("1. first\n2. second");

        await body.FillAsync("buy milk");
        await body.EvaluateAsync("t => t.setSelectionRange(0, t.value.length)");
        await Press("Task list");
        await Expect(body).ToHaveValueAsync("- [ ] buy milk");

        await body.FillAsync("Above");
        await body.EvaluateAsync("t => t.setSelectionRange(t.value.length, t.value.length)");
        await Press("Horizontal rule");
        await Expect(body).ToHaveValueAsync("Above\n\n---");

        // The table's size is asked first (F-0100).
        await body.FillAsync("");
        await Press("Table");
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert a table" });
        await Expect(dialog.GetByLabel("Columns")).ToBeFocusedAsync();
        await dialog.GetByLabel("Columns").FillAsync("2");
        await dialog.GetByLabel("Rows").FillAsync("1");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Insert" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(body).ToHaveValueAsync("| Column 1 | Column 2 |\n| --- | --- |\n|   |   |");
        await Assert.That(await body.EvaluateAsync<string>("t => t.value.slice(t.selectionStart, t.selectionEnd)")).IsEqualTo("Column 1");
    }

    [Test]
    public async Task The_code_block_dialog_finds_a_language_and_unknown_ones_are_warned_about()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");
        var codeBlock = Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" }).GetByRole(AriaRole.Button, new() { Name = "Code block", Exact = true });
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert a code block" });
        var search = dialog.GetByRole(AriaRole.Combobox, new() { Name = "Language" });

        // The selection goes into a fence for the language found by searching.
        await body.FillAsync("x = 1");
        await body.EvaluateAsync("t => t.setSelectionRange(0, t.value.length)");
        await codeBlock.ClickAsync();
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(search).ToBeFocusedAsync();
        var axe = await Page.RunAxe();
        await search.FillAsync("pyth");
        await Expect(dialog.GetByRole(AriaRole.Option, new() { Selected = true })).ToContainTextAsync("Python");
        await search.PressAsync("Enter");
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(body).ToHaveValueAsync("```python\nx = 1\n```");

        // An exact fence name comes first; without a selection the placeholder is selected to type over.
        await body.EvaluateAsync("t => t.setSelectionRange(t.value.length, t.value.length)");
        await codeBlock.ClickAsync();
        await search.FillAsync("cs");
        await search.PressAsync("Enter");
        await Expect(body).ToHaveValueAsync("```python\nx = 1\n```\n\n```csharp\ncode\n```");
        await Assert.That(await body.EvaluateAsync<string>("t => t.value.slice(t.selectionStart, t.selectionEnd)")).IsEqualTo("code");

        // Nothing found is said in the list; one Escape closes it, even after typing, and changes nothing (F-0091 L4).
        await codeBlock.ClickAsync();
        await search.FillAsync("zzzz");
        await Expect(dialog.Locator(".code-languages .none")).ToContainTextAsync("No language matches.");
        await search.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(body).ToHaveValueAsync("```python\nx = 1\n```\n\n```csharp\ncode\n```");
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();

        // A fence naming a language without a grammar is warned about after saving.
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Fences");
        await Page.GetByLabel("Slug").FillAsync("fences");
        await body.FillAsync("```python\nx = 1\n```\n\n```fortran\nIF X\n```");
        await body.PressAsync("Control+s");

        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F[^&]+$"));
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "No highlighting for fortran" })).ToBeVisibleAsync();
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "python" })).ToHaveCountAsync(0);
    }

    [Test]
    public async Task A_new_posts_slug_follows_its_title_until_edited_and_control_s_saves_from_any_field()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var title = Page.GetByLabel("Title", new() { Exact = true });
        var slug = Page.GetByLabel("Slug");

        await title.FillAsync("Első bejegyzés: hello, world!");
        await Expect(slug).ToHaveValueAsync("első-bejegyzés-hello-world");
        await Assert.That(await slug.EvaluateAsync<bool>("e => e.validity.valid")).IsTrue();
        await slug.FillAsync("from-the-title");
        await title.FillAsync("Another title");
        await Expect(slug).ToHaveValueAsync("from-the-title");

        // F-0086: Save is in reach from the title too, and the bar stays at the top.
        await Expect(Page.Locator(".editor-top")).ToHaveCSSAsync("position", "sticky");
        await title.PressAsync("Control+s");
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("path=posts%2Ffrom-the-title\\.md$"));
    }

    [Test]
    public async Task Ctrl_s_saves_before_any_field_has_the_focus()
    {
        // F-0176: with nothing changed and nothing focused, the browser's "Save page" opened instead.
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var draft = new ContentDraft { Title = "Saved by keyboard", Slug = "saved-by-keyboard", Date = new DateOnly(2026, 11, 18), Status = ContentStatus.Draft, Body = "Text." };
        var created = (ContentSaved)await editor.SaveAsync(null, draft, null, CancellationToken.None);
        await Page.OpenAsync(site.At($"/admin/edit?path={Uri.EscapeDataString(created.Path)}"));
        await Assert.That(await Page.EvaluateAsync<string>("() => document.activeElement?.tagName ?? ''")).IsEqualTo("BODY");

        await Page.Keyboard.PressAsync("Control+s");

        // Saved (the draft gets its author) rather than a browser dialog.
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasTextRegex = new System.Text.RegularExpressions.Regex("^(Saved\\.|Nothing had changed)") })).ToBeVisibleAsync();
    }

    [Test]
    public async Task Pasted_tags_with_commas_become_several_and_a_new_post_s_date_is_local()
    {
        // F-0119: "a, b" became one tag, a,-b; a new post's date was the UTC date.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Add a tag").FillAsync("first, second one");
        await Page.GetByLabel("Add a tag").PressAsync("Enter");
        var local = await Page.EvaluateAsync<string>("() => { const d = new Date(); return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`; }");

        await Expect(Page.Locator("input[name='Form.Tags']")).ToHaveValueAsync("first, second-one");
        await Expect(Page.GetByLabel("Date", new() { Exact = true })).ToHaveValueAsync(local);
    }

    [Test]
    public async Task Control_s_saves_and_publishes()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Written in the browser");
        await Page.GetByLabel("Slug").FillAsync("written-in-the-browser");
        await Page.GetByLabel("Published").CheckAsync();
        await Page.GetByLabel("Text (Markdown)").FillAsync("Saved with the keyboard.");

        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");

        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F[^&]+$"));
        await Expect(Page.Locator(".notice[role=status]")).ToHaveTextAsync("Saved and published.");
        // U-31: the focus is on the notice, not on the page's top.
        await Expect(Page.Locator(".notice[role=status]")).ToBeFocusedAsync();
        await Page.OpenAsync(site.At("/blog/written-in-the-browser"));
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Written in the browser", Level = 1 })).ToBeVisibleAsync();
    }

    [Test]
    public async Task A_published_posts_changes_wait_until_published_and_discarding_asks_first()
    {
        // ADR 0013: Save keeps a published post's changes beside it; the site shows the published version.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Kept public");
        await Page.GetByLabel("Slug").FillAsync("kept-public");
        await Page.GetByLabel("Published").CheckAsync();
        await Page.GetByLabel("Text (Markdown)").FillAsync("The published text.");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");
        await Expect(Page.Locator(".notice[role=status]")).ToHaveTextAsync("Saved and published.");
        // The page's scripts have run (F-0308): Ctrl+S is theirs.
        await Expect(Page.Locator(".notice[role=status]")).ToBeFocusedAsync();

        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Kept public, changed");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");
        await Expect(Page.Locator(".notice[role=status]")).ToHaveTextAsync("Saved. The changes aren't public yet: Save and publish puts them on the site.");
        await Expect(Page.Locator(".pending-changes")).ToContainTextAsync("These changes aren't public yet");
        var editor = Page.Url;

        await Page.OpenAsync(site.At("/blog/kept-public"));
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "Kept public", Level = 1, Exact = true })).ToBeVisibleAsync();

        // Discarding can't be undone: it asks first.
        await Page.OpenAsync(editor);
        await Page.Locator(".pending-changes").GetByRole(AriaRole.Button, new() { Name = "Discard changes" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Alertdialog, new() { Name = "Discard the changes?" });
        await Expect(dialog).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Discard changes" }).ClickAsync();

        await Expect(Page.Locator(".notice[role=status]")).ToHaveTextAsync("Changes discarded: the editor shows the published version.");
        await Expect(Page.GetByLabel("Title", new() { Exact = true })).ToHaveValueAsync("Kept public");
        await Expect(Page.Locator(".pending-changes")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task A_time_the_changes_couldnt_be_scheduled_at_comes_back_and_a_new_try_replaces_its_error()
    {
        // F-0332: after an error the field came back empty, and a new time the browser refused
        // showed its message beside the old error.
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var draft = new ContentDraft { Title = "Scheduled changes", Slug = "scheduled-changes", Date = new DateOnly(2026, 11, 30), Status = ContentStatus.Published, Body = "The public text." };
        var created = (ContentSaved)await editor.SaveAsync(null, draft, null, CancellationToken.None);
        await editor.SaveAsync(created.Path, draft with { Body = "The changed text." }, created.ETag, 1, null, SaveMode.Pending, CancellationToken.None);
        await Page.OpenAsync(site.At($"/admin/edit?path={Uri.EscapeDataString(created.Path)}"));

        var field = Page.GetByLabel("Publish them at");
        await field.FillAsync("2026-01-01 08:00");
        await Page.Locator(".pending-schedule").GetByRole(AriaRole.Button, new() { Name = "Schedule" }).ClickAsync();
        var error = Page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "that time is past" });
        await Expect(error).ToBeVisibleAsync();
        await Expect(field).ToHaveValueAsync("2026-01-01 08:00");
        await Expect(field).ToHaveAttributeAsync("title", "A date and time such as 2026-11-10 09:00");

        await field.FillAsync("tomorrow at nine");
        await Page.Locator(".pending-schedule").GetByRole(AriaRole.Button, new() { Name = "Schedule" }).ClickAsync();
        await Expect(error).ToBeHiddenAsync();
        await Assert.That(await field.EvaluateAsync<bool>("(input) => input.validity.patternMismatch")).IsTrue();
    }

    [Test]
    public async Task Control_s_right_after_a_save_saves_again()
    {
        // F-0308: the notice is in the page as the server sends it, before the page's scripts run;
        // Ctrl+S pressed then reached no handler. Its focus (U-31) comes from editor-form.js, just
        // before it handles Ctrl+S: once the notice has it, a second save works.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Saved twice");
        await Page.GetByLabel("Slug").FillAsync("saved-twice");
        await Page.GetByLabel("Text (Markdown)").FillAsync("Text.");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");
        await Expect(Page.Locator(".notice[role=status]")).ToHaveTextAsync("Saved.");
        await Expect(Page.Locator(".notice[role=status]")).ToBeFocusedAsync();

        await Page.GetByLabel("Text (Markdown)").FillAsync("Text, changed at once.");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");

        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync("Text, changed at once.");
        await Expect(Page.Locator(".unsaved-note")).ToBeEmptyAsync();
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fsaved-twice.md"));
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync("Text, changed at once.");
    }

    [Test]
    public async Task The_seo_title_counts_the_whole_title_element()
    {
        // The title while the SEO title is empty, then the SEO title; " · Example Site" adds 15.
        await Page.OpenAsync(site.At("/admin/new/post"));
        var count = Page.Locator("[data-count-for=seo-title]");

        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync(new string('a', 60));
        await Expect(count).ToHaveTextAsync("75 / 70");
        await Expect(count).ToHaveClassAsync("count over");

        await Page.GetByLabel("SEO title").FillAsync("Short");
        await Expect(count).ToHaveTextAsync("20 / 70");
        await Expect(count).ToHaveClassAsync("count");
    }

    [Test]
    public async Task The_editor_switches_layouts_counts_the_summary_and_edits_tags_as_labels()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var preview = Page.GetByRole(AriaRole.Region, new() { Name = "Live preview" });
        var layouts = Page.GetByRole(AriaRole.Group, new() { Name = "Layout" });
        var tags = Page.Locator("input[name='Form.Tags']");

        await layouts.GetByRole(AriaRole.Button, new() { Name = "Write" }).ClickAsync();
        await Expect(preview).ToBeHiddenAsync();
        await layouts.GetByRole(AriaRole.Button, new() { Name = "Split" }).ClickAsync();
        await Expect(preview).ToBeVisibleAsync();

        await Page.GetByLabel("Summary").FillAsync("Twelve chars");
        await Expect(Page.Locator("[data-count-for=summary]")).ToHaveTextAsync("12 / 160");

        var entry = Page.GetByLabel("Add a tag");
        await entry.FillAsync("Web");
        await entry.PressAsync("Enter");
        await entry.FillAsync("#notes");
        await entry.PressAsync(",");
        await Expect(tags).ToHaveValueAsync("web, notes");
        await Expect(Page.Locator(".chips .tag.teal")).ToHaveTextAsync("#web×");

        // The entry keeps the focus after each tag, so the next one is typed straight on (F-0090).
        await entry.PressSequentiallyAsync("one");
        await entry.PressAsync("Enter");
        await Page.Keyboard.TypeAsync("two");
        await Page.Keyboard.PressAsync("Enter");
        await Expect(tags).ToHaveValueAsync("web, notes, one, two");
        await Expect(entry).ToBeFocusedAsync();
        await Expect(Page.Locator("ws-tag-input [role=status]")).ToHaveTextAsync("Added #two.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Remove web" }).ClickAsync();
        await Expect(tags).ToHaveValueAsync("notes, one, two");
    }

    [Test]
    public async Task The_status_help_follows_the_chosen_status()
    {
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));
        var status = Page.GetByRole(AriaRole.Radiogroup, new() { Name = "Status" });

        await Expect(Page.GetByText("Live at /blog/notes-on-static-rendering.")).ToBeVisibleAsync();
        await status.GetByRole(AriaRole.Radio, new() { Name = "Scheduled" }).CheckAsync();
        // A public item's Scheduled takes it off until the time, as Save is pressed (F-0337).
        await Expect(Page.GetByText("Save takes it off the site at once, until the time below")).ToBeVisibleAsync();
        await Expect(Page.GetByText("Live at /blog/notes-on-static-rendering.")).ToBeHiddenAsync();
        await status.GetByRole(AriaRole.Radio, new() { Name = "Draft" }).CheckAsync();

        // A public item's Draft says Save takes it off at once (F-0336), and only that shows.
        await Expect(Page.GetByText("Save takes it off the site at once, until the time below")).ToBeHiddenAsync();
        await Expect(Page.Locator(".status-help:visible")).ToHaveTextAsync("Save takes it off the site at once; only editors see it until it's published again.");

        // Otherwise a draft has no help line (F-0099): none of the others shows.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Expect(Page.GetByRole(AriaRole.Radiogroup, new() { Name = "Status" }).GetByRole(AriaRole.Radio, new() { Name = "Draft" })).ToBeCheckedAsync();
        await Expect(Page.Locator(".status-help:visible")).ToHaveCountAsync(0);
    }

    [Test]
    [Arguments("/admin")]
    [Arguments("/admin/posts")]
    [Arguments("/admin/new/post")]
    [Arguments("/admin/edit?path=posts%2Fnotes-on-static-rendering.md")]
    [Arguments("/admin/editors")]
    [Arguments("/admin/media")]
    [Arguments("/admin/profile")]
    [Arguments("/admin/settings")]
    [Arguments("/admin/menu")]
    [Arguments("/admin/theme")]
    [Arguments("/admin/tags")]
    [Arguments("/admin/tags/suggest")]
    [Arguments("/admin/backup")]
    [Arguments("/admin/preview/post/notes-for-a-future-post")]
    [Arguments("/admin/analytics")]
    [Arguments("/admin/export?path=posts%2Fnotes-on-static-rendering.md")]
    [Arguments("/admin/versions?path=posts%2Fnotes-on-static-rendering.md")]
    [Arguments("/admin/delete?path=posts%2Fnotes-on-static-rendering.md")]
    [Arguments("/admin/media/delete?name=0e3d1bf78702-diagram.svg")]
    [Arguments("/admin/media/archive?name=0e3d1bf78702-diagram.svg")]
    [Arguments("/admin/media/replace?name=b368a21f9e93-sample.png")]
    [Arguments("/admin/media?show=archived")]
    [Arguments("/admin/posts?status=archived")]
    public async Task Editor_page_has_no_axe_or_csp_violations(string path)
    {
        await Page.WatchCspAsync();
        var response = await Page.OpenAsync(site.At(path));

        var results = await Page.RunAxe();

        await Assert.That(results.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();

        // T-0053: the strict policy is sent, and nothing on the page breaks it.
        await Assert.That(await response!.HeaderValueAsync("content-security-policy")).Contains("script-src 'self'");
        await Assert.That(await Page.CspViolationsAsync()).IsEmpty();
    }
}
