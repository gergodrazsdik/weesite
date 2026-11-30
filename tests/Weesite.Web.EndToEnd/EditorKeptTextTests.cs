using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using Weesite.Content;

namespace Weesite.Web.EndToEnd;

/// <summary>Unsaved text kept in the browser: offered back after a reload, cleared by a save or a sign-out.</summary>
internal sealed partial class EditorTests
{
    [Test]
    public async Task Signing_out_clears_the_unsaved_text_kept_in_the_browser()
    {
        await Page.OpenAsync(site.At("/admin/posts"));
        await Page.EvaluateAsync("() => { localStorage.setItem('weesite:unsaved:editor-94f6dcc0f4cf:new-post', '{}'); localStorage.setItem('weesite:unsaved:posts/old-key.md', '{}'); localStorage.setItem('something-else', 'kept'); }");

        // F-0089: the next person to sign in on this browser doesn't find it.
        // Checks the home page's address only, never its load: on a busy CI runner the home
        // page's images kept that past 30 s (F-0104). WaitForURLAsync isn't enough: when the
        // address already matches, it waits for the load state instead. The script clears the
        // keys before the form posts, so they're gone by then.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Sign out" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(site.At("/"));

        await Assert.That(await Page.EvaluateAsync<int>("() => Object.keys(localStorage).filter(k => k.startsWith('weesite:unsaved:')).length")).IsEqualTo(0);
        await Assert.That(await Page.EvaluateAsync<string?>("() => localStorage.getItem('something-else')")).IsEqualTo("kept");
    }

    [Test]
    public async Task The_top_bar_says_when_there_are_unsaved_changes_and_that_the_text_is_kept()
    {
        // U-41: the bar kept saying "saved …" while the text changed.
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));
        var note = Page.Locator(".editor-top [data-unsaved-note]");
        var body = Page.GetByLabel("Text (Markdown)");
        var text = await body.InputValueAsync();
        await Expect(note).ToHaveAttributeAsync("role", "status");
        await Expect(note).ToHaveTextAsync("");

        await body.FillAsync(text + " More.");
        await Expect(note).ToHaveTextAsync("unsaved changes; the text is kept in this browser");

        // Back as it was: nothing unsaved.
        await body.FillAsync(text);
        await Expect(note).ToHaveTextAsync("");

        // A change the browser doesn't keep, the status, is still unsaved.
        await Page.GetByLabel("Archived").CheckAsync();
        await Expect(note).ToHaveTextAsync("unsaved changes");
    }

    [Test]
    public async Task Unsaved_text_is_offered_back_after_a_reload()
    {
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"));
        var body = Page.GetByLabel("Text (Markdown)");
        await body.PressAsync("Control+End");
        await body.PressSequentiallyAsync(" An unsaved sentence.");
        await Page.WaitForFunctionAsync("() => (localStorage.getItem('weesite:unsaved:editor-94f6dcc0f4cf:posts/hello-world.md') ?? '').includes('An unsaved sentence.')");

        await Page.ReopenAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Restore" }).ClickAsync();

        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("An unsaved sentence\\.$"));
    }

    [Test]
    public async Task The_title_summary_and_tags_are_kept_too_and_cleared_text_isnt_offered()
    {
        const string Key = "weesite:unsaved:editor-94f6dcc0f4cf:posts/notes-on-static-rendering.md";
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));

        // F-0091 L20: the fields come back with the text.
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("A title not saved");
        await Page.GetByLabel("Add a tag").FillAsync("unsaved");
        await Page.GetByLabel("Add a tag").PressAsync("Enter");
        await Page.WaitForFunctionAsync($"() => (localStorage.getItem('{Key}') ?? '').includes('unsaved')");
        await Page.ReopenAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Restore" }).ClickAsync();
        await Expect(Page.GetByLabel("Title", new() { Exact = true })).ToHaveValueAsync("A title not saved");
        await Expect(Page.Locator("input[name='Form.Tags']")).ToHaveValueAsync("web, performance, unsaved");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Remove unsaved" })).ToBeVisibleAsync();

        // F-0091 L21: back to what's stored, or the text only cleared, nothing is kept or offered.
        await Page.ReopenAsync();

        // U-45: Discard asks first, in the bar's place, so the toolbar under it stays where it was.
        // Measured once the bar says what it offers: its message comes a moment after it's shown.
        var toolbar = Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" });
        await Expect(Page.GetByText(new System.Text.RegularExpressions.Regex("^Unsaved changes from"))).ToBeVisibleAsync();
        var top = (await toolbar.BoundingBoxAsync())!.Y;
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discard", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Keep them" })).ToBeFocusedAsync();
        // U-01: the safe answer first, as everywhere in the admin.
        await Expect(Page.Locator(".notice.restore button")).ToHaveTextAsync(["Keep them", "Discard them"]);
        await Assert.That(Math.Abs((await toolbar.BoundingBoxAsync())!.Y - top)).IsLessThan(1);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Keep them" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Restore" })).ToBeVisibleAsync();
        await Assert.That(await Page.EvaluateAsync<bool>($"() => localStorage.getItem('{Key}') !== null")).IsTrue();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discard", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discard them" }).ClickAsync();
        await Expect(Page.GetByText("The kept changes were discarded.")).ToBeVisibleAsync();
        await Assert.That(Math.Abs((await toolbar.BoundingBoxAsync())!.Y - top)).IsLessThan(1);
        await Assert.That(await Page.EvaluateAsync<bool>($"() => localStorage.getItem('{Key}') === null")).IsTrue();
        await Page.GetByLabel("Text (Markdown)").FillAsync("Changed.");
        await Page.WaitForFunctionAsync($"() => (localStorage.getItem('{Key}') ?? '').includes('Changed.')");
        await Page.GetByLabel("Text (Markdown)").FillAsync("");
        await Page.WaitForFunctionAsync($"() => localStorage.getItem('{Key}') === null");
        await Page.ReopenAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Restore" })).ToHaveCountAsync(0);
    }

    [Test]
    public async Task A_new_posts_unsaved_text_is_cleared_by_its_first_save()
    {
        // F-0050: the text of a new post was kept under "new post" after it was saved, and offered
        // on the next new post.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Saved once");
        await Page.GetByLabel("Slug").FillAsync("saved-once");
        var body = Page.GetByLabel("Text (Markdown)");
        await body.PressSequentiallyAsync("Typed before the first save.");
        await Page.WaitForFunctionAsync("() => (localStorage.getItem('weesite:unsaved:editor-94f6dcc0f4cf:new-post') ?? '').includes('first save')");

        await body.PressAsync("Control+s");
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F[^&]+$"));

        // The address changes as the saved page starts loading; its Markdown editor clears what was
        // kept once its scripts have run. Leaving before that, as a test can within milliseconds,
        // left the text behind (F-0185).
        await Page.WaitForFunctionAsync("() => localStorage.getItem('weesite:unsaved:editor-94f6dcc0f4cf:new-post') === null");
        await Page.OpenAsync(site.At("/admin/new/post"));

        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync("");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Restore" })).ToHaveCountAsync(0);
        await Assert.That(await Page.EvaluateAsync<string?>("() => localStorage.getItem('weesite:unsaved:editor-94f6dcc0f4cf:new-post')")).IsNull();
    }

    [Test]
    public async Task Text_typed_after_a_save_survives_a_reload_of_the_saved_address()
    {
        // F-0110: loading the address a save led to (then with saved=1) deleted what was kept, whatever its version.
        const string Key = "weesite:unsaved:editor-94f6dcc0f4cf:posts/kept-after-saving.md";
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Kept after saving");
        await Page.GetByLabel("Slug").FillAsync("kept-after-saving");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F[^&]+$"));
        await Page.GetByLabel("Text (Markdown)").PressSequentiallyAsync("Typed after the save.");
        await Page.WaitForFunctionAsync($"() => (localStorage.getItem('{Key}') ?? '').includes('after the save')");

        await Page.ReopenAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Restore" }).ClickAsync();
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync("Typed after the save.");

        // Kept from an earlier version (saved since elsewhere): offered, and said so. On the
        // address a save leads to, such text is what was just saved, and isn't offered.
        // (Set on a fresh load: the restored text above is kept again a moment after its input.)
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fkept-after-saving.md"));
        await Page.EvaluateAsync($"() => localStorage.setItem('{Key}', JSON.stringify({{ text: 'From before.', etag: 'an-older-version', at: '2026-11-10T16:33:13.000Z' }}))");
        await Page.ReopenAsync();
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Unsaved changes" })).ToContainTextAsync("made to an earlier version");
    }

    [Test]
    public async Task Unsaved_text_offered_back_shows_its_time_in_utc()
    {
        // F-0050: the time was in the browser's own format; the editor shows the others as
        // yyyy-MM-dd HH:mm UTC.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.EvaluateAsync("() => localStorage.setItem('weesite:unsaved:editor-94f6dcc0f4cf:new-post', JSON.stringify({ text: 'Kept.', etag: '', at: '2026-11-10T16:33:13.000Z' }))");

        await Page.ReopenAsync();

        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Unsaved changes" })).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^Unsaved changes from 2026-11-10 16:33 UTC\\."));
    }

    [Test]
    public async Task Restoring_text_made_to_an_earlier_version_meets_the_newer_save_as_a_conflict()
    {
        // F-0248: Restore kept the page's version, so a save replaced the newer one without a
        // conflict; and the offer was a live region born with its text, never announced.
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var draft = new ContentDraft { Title = "Restored over", Slug = "restored-over", Date = new DateOnly(2026, 11, 23), Status = ContentStatus.Draft, Body = "The first text." };
        var created = (ContentSaved)await editor.SaveAsync(null, draft, null, CancellationToken.None);
        await editor.SaveAsync(created.Path, draft with { Body = "Saved by an app." }, created.ETag, CancellationToken.None);
        var kept = System.Text.Json.JsonSerializer.Serialize(new { text = "Typed against the first text.", etag = created.ETag, at = "2026-11-23T09:00:00.000Z" });
        await Page.OpenAsync(site.At($"/admin/edit?path={Uri.EscapeDataString(created.Path)}"));
        await Page.EvaluateAsync("([key, value]) => localStorage.setItem(key, value)", new[] { "weesite:unsaved:editor-94f6dcc0f4cf:" + created.Path, kept });

        await Page.ReopenAsync();
        var offer = Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Unsaved changes" });
        await Expect(offer).ToContainTextAsync("made to an earlier version");
        await Expect(offer.GetByRole(AriaRole.Button)).ToHaveCountAsync(0);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Restore" }).ClickAsync();
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync("Typed against the first text.");
        await Page.GetByLabel("Text (Markdown)").PressAsync("Control+s");

        await Expect(Page.GetByRole(AriaRole.Alert).Filter(new() { HasText = "Someone saved this since you opened it" })).ToBeVisibleAsync();
        var stored = await editor.OpenAsync(created.Path, CancellationToken.None);
        await Assert.That(stored!.Draft.Body).Contains("Saved by an app.");
    }

    [Test]
    public async Task An_edit_typed_just_before_leaving_asks_and_is_kept_before_the_page_has_loaded()
    {
        // F-0329: the copy was written 800 ms after typing stopped, and nothing wrote it on leaving;
        // and the leave check's baseline waited for the page's load, which a slow image holds up.
        const string Key = "weesite:unsaved:editor-94f6dcc0f4cf:posts/hello-world.md";
        var asked = new List<string>();
        Page.Dialog += (_, dialog) =>
        {
            asked.Add(dialog.Type);
            _ = dialog.AcceptAsync();
        };

        // The social card's image never comes, so the page never loads.
        await Page.RouteAsync("**/og/**", _ => Task.CompletedTask);
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"), new() { WaitUntil = WaitUntilState.DOMContentLoaded });
        await Expect(Page.GetByRole(AriaRole.Toolbar, new() { Name = "Formatting" })).ToBeVisibleAsync();
        await Assert.That(await Page.EvaluateAsync<string>("() => document.readyState")).IsNotEqualTo("complete");

        var body = Page.GetByLabel("Text (Markdown)");
        await body.PressAsync("Control+End");
        await body.PressSequentiallyAsync(" Typed just before leaving.");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEquivalentTo(["beforeunload"]);
        await Assert.That(await Page.EvaluateAsync<string?>($"() => localStorage.getItem('{Key}')")).Contains("Typed just before leaving.");

        await Page.UnrouteAllAsync(new() { Behavior = UnrouteBehavior.IgnoreErrors });
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Restore" }).ClickAsync();
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("Typed just before leaving\\.$"));
    }

    [Test]
    public async Task A_save_that_changed_nothing_drops_the_kept_copy_and_new_edits_hide_saved()
    {
        // F-0330: text removed by hand within the 800 ms before saving was kept, and as the save
        // changed nothing, the version stayed and the copy was offered back. F-0336: "Saved."
        // stayed on screen beside new unsaved edits.
        const string Key = "weesite:unsaved:editor-94f6dcc0f4cf:posts/notes-on-static-rendering.md";
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));
        var body = Page.GetByLabel("Text (Markdown)");
        var text = await body.InputValueAsync();
        await body.FillAsync(text + " Removed again.");
        await Page.WaitForFunctionAsync($"() => (localStorage.getItem('{Key}') ?? '').includes('Removed again.')");

        await body.FillAsync(text);
        await body.PressAsync("Control+s");
        var notice = Page.Locator(".notice[role=status][data-saved-notice]");
        await Expect(notice).ToHaveTextAsync("Nothing had changed, so no new version was saved.");
        await Page.WaitForFunctionAsync($"() => localStorage.getItem('{Key}') === null");

        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Notes, edited after saving");
        await Expect(notice).ToBeHiddenAsync();
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Notes on static rendering");
        await Expect(notice).ToBeVisibleAsync();

        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync(text);
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Restore" })).ToHaveCountAsync(0);
    }

    [Test]
    public async Task Leaving_with_unsaved_changes_asks_first_and_saving_doesnt()
    {
        // T-0109: the browser's "Leave site?" question, only when something changed.
        var asked = new List<string>();
        Page.Dialog += (_, dialog) =>
        {
            asked.Add(dialog.Type);
            _ = dialog.AcceptAsync();
        };

        // Unchanged: leaves without asking.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEmpty();

        // Changed: asks, and leaves once accepted.
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Never saved");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEquivalentTo(["beforeunload"]);

        // A table inserted (its dialog's form submits inside the editor's): still asks (F-0114).
        asked.Clear();
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Table" }).ClickAsync();
        await Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert a table" }).GetByRole(AriaRole.Button, new() { Name = "Insert" }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEquivalentTo(["beforeunload"]);

        // Saved: no question.
        asked.Clear();
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByLabel("Title", new() { Exact = true }).FillAsync("Saved before leaving");
        await Page.GetByLabel("Slug").FillAsync("saved-before-leaving");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/edit\\?path=posts%2F[^&]+$"));
        await Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEmpty();
    }
}
