using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Weesite.Content;

namespace Weesite.Web.EndToEnd;

/// <summary>The site's pages in the admin: settings, menu, colour theme, tags, backup and editors.</summary>
internal sealed partial class EditorTests
{
    [Test]
    public async Task Choosing_a_groups_colour_shows_what_applying_would_change()
    {
        // T-0144: with the script, the rows follow the group's colour as it's chosen.
        await Page.OpenAsync(site.At("/admin/tags/suggest"));
        var colour = Page.GetByLabel("Colour of group 1");
        var suggested = await colour.InputValueAsync();
        var other = TagDetails.Colours.First(c => c != suggested);
        var group = Page.GetByRole(AriaRole.Region, new() { NameRegex = new System.Text.RegularExpressions.Regex("^Group 1,") });
        var firstRow = group.GetByRole(AriaRole.Row).Nth(1);

        await colour.SelectOptionAsync(other);

        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Show these colours" })).ToBeHiddenAsync();
        await Expect(firstRow.GetByRole(AriaRole.Cell).First).ToHaveTextAsync(new System.Text.RegularExpressions.Regex($"(to|already) {other}$"));
        await Expect(group.GetByRole(AriaRole.Checkbox, new() { NameRegex = new System.Text.RegularExpressions.Regex($"^Apply {other} to #") }).First).ToBeAttachedAsync();
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task The_menu_editor_moves_items_and_renumbers_their_positions()
    {
        await Page.OpenAsync(site.At("/admin/menu"));
        var rows = Page.Locator(".menu-row");
        var first = rows.Nth(0);

        await Expect(first.GetByLabel("Position")).ToBeHiddenAsync();
        await Expect(first.GetByRole(AriaRole.Button, new() { Name = "Move Blog up" })).ToBeDisabledAsync();
        await first.GetByRole(AriaRole.Button, new() { Name = "Move Blog down" }).ClickAsync();

        await Expect(rows.Nth(1).GetByLabel("Label")).ToHaveValueAsync("Blog");
        await Expect(rows.Nth(0).GetByLabel("Label")).ToHaveValueAsync("About");
        await Expect(rows.Nth(1).GetByLabel("Position", new() { Exact = true })).ToHaveValueAsync("2");
        await Expect(Page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Blog: position 2 of 5");
        await Expect(Page.Locator(".menu-preview li").First).ToHaveTextAsync("About");
        await Expect(rows.Nth(0).GetByLabel("Address")).ToBeDisabledAsync();
        await Expect(rows.Nth(0).GetByLabel("Address")).ToHaveValueAsync("/about");
        await rows.Nth(0).GetByLabel("Goes to").SelectOptionAsync("");
        await Expect(rows.Nth(0).GetByLabel("Address")).ToBeEnabledAsync();
        await Expect(rows.Nth(0).GetByLabel("Address")).ToHaveValueAsync("");
        await Expect(rows.Nth(0).GetByLabel("Address")).ToHaveAttributeAsync("placeholder", "/tags");
        await rows.Nth(0).GetByLabel("Address").FillAsync("/notes");
        await rows.Nth(0).GetByLabel("Goes to").SelectOptionAsync("/contact");
        await Expect(rows.Nth(0).GetByLabel("Address")).ToHaveValueAsync("/contact");
        await rows.Nth(0).GetByLabel("Goes to").SelectOptionAsync("");
        await Expect(rows.Nth(0).GetByLabel("Address")).ToHaveValueAsync("/notes");
    }

    [Test]
    public async Task Moving_a_menu_item_to_the_top_with_the_keyboard_keeps_the_focus_in_its_row()
    {
        // F-0248: the pressed Move up was disabled at the top, and the focus fell to the page.
        await Page.OpenAsync(site.At("/admin/menu"));
        var rows = Page.Locator(".menu-row");
        await rows.Nth(1).GetByRole(AriaRole.Button, new() { Name = "Move About up" }).FocusAsync();

        await Page.Keyboard.PressAsync("Enter");

        await Expect(rows.Nth(0).GetByLabel("Label")).ToHaveValueAsync("About");
        await Expect(rows.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Move About down" })).ToBeFocusedAsync();
    }

    [Test]
    public async Task Leaving_the_menu_with_unsaved_changes_asks_first_and_saving_doesnt()
    {
        // F-0335: the browser's "Leave site?" question, as the editor and the media page ask.
        var asked = new List<string>();
        Page.Dialog += (_, dialog) =>
        {
            asked.Add(dialog.Type);
            _ = dialog.AcceptAsync();
        };
        var rows = Page.Locator(".menu-row");
        var posts = Page.GetByRole(AriaRole.Link, new() { Name = "Posts" }).First;

        // Moved down and back up: nothing changed, so it leaves without asking.
        await Page.OpenAsync(site.At("/admin/menu"));
        await rows.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Move Blog down" }).ClickAsync();
        await rows.Nth(1).GetByRole(AriaRole.Button, new() { Name = "Move Blog up" }).ClickAsync();
        await Expect(rows.Nth(0).GetByLabel("Label")).ToHaveValueAsync("Blog");
        await posts.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEmpty();

        // Moved: asks, and leaves once accepted.
        await Page.OpenAsync(site.At("/admin/menu"));
        await rows.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Move Blog down" }).ClickAsync();
        await Expect(rows.Nth(1).GetByLabel("Label")).ToHaveValueAsync("Blog");
        await posts.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEquivalentTo(["beforeunload"]);

        // Saved: no question, neither on the way nor after. The save is answered here, as the menu
        // page answers a save, rather than written: the other tests share this site and save
        // settings meanwhile, so a real save could be refused as changed and leave nothing to see.
        asked.Clear();
        await Page.RouteAsync("**/admin/menu", async route =>
        {
            if (route.Request.Method == "POST")
            {
                await route.FulfillAsync(new() { Status = 303, Headers = new Dictionary<string, string> { ["Location"] = site.At("/admin/menu") } });
                return;
            }

            await route.ContinueAsync();
        });
        await Page.OpenAsync(site.At("/admin/menu"));
        await rows.Nth(0).GetByLabel("Label").FillAsync("Blog changed");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(rows.Nth(0).GetByLabel("Label")).ToHaveValueAsync("Blog");
        await Page.UnrouteAllAsync();
        await posts.ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/posts$"));
        await Assert.That(asked).IsEmpty();
    }

    [Test]
    public async Task The_menu_editor_reorders_rows_by_dragging_their_number()
    {
        await Page.OpenAsync(site.At("/admin/menu"));
        var rows = Page.Locator(".menu-row");

        // Drag Blog's number below About's row, with the mouse as a person would.
        await rows.Nth(0).Locator(".num").DragToAsync(rows.Nth(1), new() { TargetPosition = new() { X = 20, Y = 40 } });

        await Expect(rows.Nth(0).GetByLabel("Label")).ToHaveValueAsync("About");
        await Expect(rows.Nth(1).GetByLabel("Label")).ToHaveValueAsync("Blog");
        await Expect(rows.Nth(1).GetByLabel("Position", new() { Exact = true })).ToHaveValueAsync("2");
        await Expect(rows.Nth(1).Locator(".num")).ToHaveTextAsync("2");
        await Expect(Page.Locator(".menu-preview li").First).ToHaveTextAsync("About");
        await Expect(Page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Blog: position 2 of 5");
    }

    [Test]
    public async Task The_theme_editor_checks_contrast_and_previews_as_colours_change()
    {
        await Page.OpenAsync(site.At("/admin/theme"));
        var light = Page.GetByRole(AriaRole.Group, new() { Name = "Light" });
        var textOnBackground = Page.Locator("tr[data-mode=light][data-fg=text][data-bg=bg]");

        await Expect(textOnBackground.Locator("td").Nth(3)).ToHaveTextAsync("Passes");
        await light.GetByLabel("Text", new() { Exact = true }).FillAsync("#999999");

        await Expect(textOnBackground.Locator("td").Nth(3)).ToHaveTextAsync("Too low");
        await Expect(Page.Locator("[data-summary]")).ToHaveTextAsync("3 of 26 checks fail");

        // The comment bars need 3 : 1 against the background (T-0170).
        await light.GetByLabel("Comment bar: an editor", new() { Exact = true }).FillAsync("#eeeeee");
        await Expect(Page.Locator("tr[data-mode=light][data-fg=comment-editor][data-bg=bg] td").Nth(3)).ToHaveTextAsync("Too low");
        await Expect(Page.Locator("[data-summary]")).ToHaveTextAsync("4 of 26 checks fail");
        await Expect(Page.Locator("[data-summary]")).ToHaveAttributeAsync("role", "status");
        await Expect(textOnBackground.Locator("td").Nth(2)).ToContainTextAsync("2.8 : 1");
        await Expect(light.GetByLabel("Text (Light): colour picker", new() { Exact = true })).ToHaveValueAsync("#999999");
        var sampleText = await Page.Locator(".theme-sample[data-mode=light]").EvaluateAsync<string>("e => getComputedStyle(e).color");
        await Assert.That(sampleText).IsEqualTo("rgb(153, 153, 153)");
    }

    [Test]
    public async Task The_tags_page_colours_the_select_as_a_colour_is_chosen()
    {
        await Page.OpenAsync(site.At("/admin/tags"));
        var select = Page.GetByLabel("Colour of #web");

        await select.SelectOptionAsync("pink");

        await Expect(select).ToHaveClassAsync("colour-select pink");
    }

    [Test]
    public async Task The_backup_streams_from_the_real_server_as_a_valid_zip()
    {
        // Kestrel refuses synchronous writes, which the in-memory test server allows: this
        // checks the zip is written asynchronously all the way to its last byte. The button posts
        // the backup page's form (T-0122).
        await Page.OpenAsync(site.At("/admin/backup"));

        var download = await Page.RunAndWaitForDownloadAsync(() => Page.GetByRole(AriaRole.Button, new() { Name = "Download the backup (.zip)" }).ClickAsync());
        await using var stream = await download.CreateReadStreamAsync();
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer);
        buffer.Position = 0;
        using var zip = new System.IO.Compression.ZipArchive(buffer);

        await Assert.That(download.SuggestedFilename).StartsWith("weesite-backup-");
        await Assert.That(zip.GetEntry("content/posts/hello-world.md")).IsNotNull();
        await Assert.That(zip.Entries.Count(e => e.FullName.StartsWith("media/", StringComparison.Ordinal))).IsGreaterThan(10);
    }

    [Test]
    public async Task A_backup_imports_through_the_review_without_scripts()
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in new[]
            {
                ("weesite-backup.json", """{"format":1,"site":"Other Site","exportedAt":"2026-11-10T09:00:00Z"}"""),
                ("content/posts/from-a-backup.md", "---\ntitle: \"From a backup\"\nslug: from-a-backup\ndate: 2026-11-01\n---\n\nImported text.\n"),
                ("content/posts/hello-world.md", "---\ntitle: \"Hello, world\"\nslug: hello-world\ndate: 2026-01-15\n---\n\nA different text.\n"),
            })
            {
                await using var stream = await zip.CreateEntry(name).OpenAsync();
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(text));
            }
        }

        await Page.OpenAsync(site.At("/admin/backup"));
        await Page.GetByLabel("Backup zip").SetInputFilesAsync(new FilePayload { Name = "backup.zip", MimeType = "application/zip", Buffer = buffer.ToArray() });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload and review" }).ClickAsync();

        await Expect(Page.GetByText("From Other Site, exported 2026-11-10 09:00:00 UTC.")).ToBeVisibleAsync();
        await Expect(Page.GetByLabel("Overwrite Hello, world")).Not.ToBeCheckedAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Import", Exact = true }).ClickAsync();

        await Expect(Page.GetByRole(AriaRole.Status)).ToHaveTextAsync("Imported: 1 added, 0 overwritten, 1 kept as they were.");
        await Page.OpenAsync(site.At("/blog/from-a-backup"));
        await Expect(Page.GetByRole(AriaRole.Heading, new() { Name = "From a backup", Level = 1 })).ToBeVisibleAsync();
    }

    [Test]
    public async Task Site_settings_save_twice_in_a_row()
    {
        await Page.OpenAsync(site.At("/admin/settings"));
        var tagline = Page.GetByLabel("Tagline");
        var before = await tagline.InputValueAsync();

        await tagline.FillAsync(before + " (1)");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved" })).ToBeVisibleAsync();
        await Page.GetByLabel("Tagline").FillAsync(before);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).ClickAsync();

        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Saved" })).ToBeVisibleAsync();
        await Expect(Page.GetByLabel("Tagline")).ToHaveValueAsync(before);
    }

    [Test]
    public async Task Each_editor_has_the_invitation_to_copy()
    {
        await Page.OpenAsync(site.At("/admin/editors"));

        // ADR 0010: without email, the page says so; the row's Invitation button opens it to copy.
        await Expect(Page.GetByText("Email isn't set up, so no invitation is sent")).ToBeVisibleAsync();
        var open = Page.GetByRole(AriaRole.Button, new() { Name = "Invitation for writer@example.com" });
        await open.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Invitation for writer@example.com" });
        var text = dialog.GetByRole(AriaRole.Textbox, new() { Name = "The invitation's text" });
        await Expect(text).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("^admin@example\\.com has added you to Example Site as an author\\."));
        await Expect(text).ToHaveJSPropertyAsync("readOnly", true);
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Copy" })).ToBeVisibleAsync();
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();

        // Close shuts it, and focus goes back to the button.
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Close" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(open).ToBeFocusedAsync();
    }

    [Test]
    public async Task Removing_an_editor_asks_first()
    {
        await Page.OpenAsync(site.At("/admin/editors"));
        await Page.GetByLabel("Email address").FillAsync("asked@example.com");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Add" }).ClickAsync();
        var remove = Page.GetByRole(AriaRole.Button, new() { Name = "Remove asked@example.com" });
        await Expect(remove).ToBeVisibleAsync();

        // F-0091 L13: a dialog asks; Cancel keeps the editor, the dialog's Remove removes them.
        await remove.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Alertdialog);
        await Expect(dialog).ToContainTextAsync("Remove asked@example.com?");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" })).ToBeFocusedAsync();

        // The dialog's buttons don't touch (maintainer, 2026-11-13).
        await Expect(dialog.Locator(".dialog-actions")).ToHaveCSSAsync("column-gap", "8px");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(remove).ToBeFocusedAsync();

        await remove.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Remove", Exact = true }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("status=removed$"));
        await Expect(remove).ToHaveCountAsync(0);
    }

    [Test]
    public async Task The_home_page_selector_shows_only_when_the_home_page_has_a_page()
    {
        // F-0053.
        await Page.OpenAsync(site.At("/admin/settings"));
        var page = Page.GetByLabel("Page", new() { Exact = true });

        await Page.GetByRole(AriaRole.Radio, new() { Name = "The latest posts", Exact = true }).CheckAsync();
        await Expect(page).ToBeHiddenAsync();
        await Page.GetByRole(AriaRole.Radio, new() { Name = "A page, then the latest posts", Exact = true }).CheckAsync();
        await Expect(page).ToBeVisibleAsync();
        await Page.GetByRole(AriaRole.Radio, new() { Name = "A page", Exact = true }).CheckAsync();
        await Expect(page).ToBeVisibleAsync();
    }

    [Test]
    public async Task The_search_index_section_keeps_its_distance_from_the_save_button()
    {
        // F-0049: .section's margin: 0, later in admin.css, removed the section's top margin, so its
        // divider touched the settings' Save button.
        await Page.OpenAsync(site.At("/admin/settings"));
        var save = await Page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true }).BoundingBoxAsync();
        var index = await Page.GetByRole(AriaRole.Region, new() { Name = "Search index" }).BoundingBoxAsync();

        await Assert.That(index!.Y - (save!.Y + save.Height)).IsGreaterThanOrEqualTo(24);
    }
}
