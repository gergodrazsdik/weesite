using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>Media in the admin: the media picker, the social card image, and the Media page.</summary>
internal sealed partial class EditorTests
{
    [Test]
    public async Task A_media_card_s_copy_says_so_in_a_status_region()
    {
        // F-0117: the button's own text changed under its aria-label, which isn't announced.
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await Page.OpenAsync(site.At("/admin/media"));

        await Page.GetByRole(AriaRole.Button, new() { Name = "Copy the Markdown for" }).First.ClickAsync();

        await Expect(Page.Locator("#copy-status")).ToHaveTextAsync("Copied.");
    }

    [Test]
    public async Task The_social_card_image_is_chosen_in_a_dialog()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));

        // F-0098: a dialog of images (no SVG), filling the image and its description.
        await Page.GetByRole(AriaRole.Button, new() { Name = "Choose an image…" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Choose the image" });
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "diagram.svg" })).ToHaveCountAsync(0);

        // T-0123: no banner or content info landmark of its own; NVDA listed them as the page's.
        await Expect(dialog.GetByRole(AriaRole.Banner)).ToHaveCountAsync(0);
        await Expect(dialog.GetByRole(AriaRole.Contentinfo)).ToHaveCountAsync(0);
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await dialog.GetByLabel("Description of the image (alt text)").FillAsync("A blue square");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();

        await Expect(dialog).ToBeHiddenAsync();
        await Expect(Page.GetByLabel("Image", new() { Exact = true })).ToHaveValueAsync("/media/b368a21f9e93-sample.png");
        await Expect(Page.GetByLabel("Image description (alt text)")).ToHaveValueAsync("A blue square");
        await Expect(Page.Locator("img.og-card")).ToHaveAttributeAsync("src", "/media/b368a21f9e93-sample.png");

        // The body's own picker is still the one in the text's toolbar.
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" })).ToHaveCountAsync(1);
    }

    [Test]
    public async Task A_stored_image_brings_the_description_it_was_uploaded_with()
    {
        // F-0139: the list gives each image's kept description (the endpoint is tested on its own;
        // here the list says the sample has one).
        await Page.RouteAsync("**/admin/media.json", async route =>
        {
            var response = await route.FetchAsync();
            var files = System.Text.Json.Nodes.JsonNode.Parse(await response.TextAsync())!.AsArray();
            foreach (var file in files)
            {
                if ((string?)file!["name"] == "b368a21f9e93-sample.png")
                {
                    file["alt"] = "A small blue square";
                }
            }

            await route.FulfillAsync(new() { Response = response, Body = files.ToJsonString() });
        });
        await Page.OpenAsync(site.At("/admin/new/post"));

        await Page.GetByRole(AriaRole.Button, new() { Name = "Choose an image…" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Choose the image" });
        var alt = dialog.GetByLabel("Description of the image (alt text)");
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await Expect(alt).ToHaveValueAsync("A small blue square");
        // U-42: the note under the field says what choosing did, and when there's nothing to bring.
        var note = dialog.Locator(".alt-note");
        await Expect(note).ToHaveTextAsync("Filled in with the description sample.png was uploaded with. Change it if this place needs another.");

        // Another image without one takes its place; a typed description stays.
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("gradient");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "gradient.jpg" }).ClickAsync();
        await Expect(alt).ToHaveValueAsync("");
        await Expect(note).ToHaveTextAsync("gradient.jpg has no stored description: describe it above.");
        await alt.FillAsync("A gradient, typed");
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await Expect(alt).ToHaveValueAsync("A gradient, typed");
        await Expect(note).ToHaveTextAsync("Your description stays. sample.png was uploaded with: “A small blue square”.");

        // Cleared, the next choice fills it again.
        await alt.FillAsync("");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await Expect(alt).ToHaveValueAsync("A small blue square");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Use", Exact = true }).ClickAsync();
        await Expect(Page.GetByLabel("Image description (alt text)")).ToHaveValueAsync("A small blue square");
    }

    [Test]
    public async Task The_media_picker_inserts_a_stored_image_with_its_description()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");
        await body.FillAsync("Before.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        var sample = dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" });
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");

        var insert = dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true });
        await insert.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Choose a file to upload, or a stored file.");
        await sample.ClickAsync();
        await Expect(sample).ToHaveAttributeAsync("aria-pressed", "true");
        await insert.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Alert)).ToHaveTextAsync("Describe the image first (alt text).");
        await dialog.GetByLabel("Description of the image (alt text)").FillAsync("A blue square");
        await insert.ClickAsync();

        // A paragraph of its own (U-43).
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(body).ToHaveValueAsync("Before.\n\n![A blue square](/media/b368a21f9e93-sample.png)\n\n");
        await Expect(Page.GetByRole(AriaRole.Region, new() { Name = "Live preview" }).GetByRole(AriaRole.Img, new() { Name = "A blue square" })).ToBeVisibleAsync();

        // Ctrl+Z takes the insert back, as the editor's own edits (F-0337).
        await Expect(body).ToBeFocusedAsync();
        await Page.Keyboard.PressAsync("Control+z");
        await Expect(body).ToHaveValueAsync("Before.");
    }

    [Test]
    public async Task An_image_inserted_before_the_text_had_a_cursor_goes_at_its_end()
    {
        // U-43: it went in at the very start, glued to the first paragraph. Where the cursor was
        // last, it goes there.
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"));
        var body = Page.GetByLabel("Text (Markdown)");
        var text = await body.InputValueAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await dialog.GetByLabel("Description of the image (alt text)").FillAsync("A blue square");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        var after = await body.InputValueAsync();
        await Assert.That(after).StartsWith(text);
        await Assert.That(after[text.Length..]).IsEqualTo((text is [.., '\n'] ? "\n" : "\n\n") + "![A blue square](/media/b368a21f9e93-sample.png)\n\n");

        // At the cursor, left after the first word.
        await body.EvaluateAsync("t => { t.focus(); t.setSelectionRange(4, 4); t.blur(); }");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await dialog.GetByLabel("Description of the image (alt text)").FillAsync("Second");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true }).ClickAsync();
        await Expect(body).ToHaveValueAsync(after[..4] + "\n\n![Second](/media/b368a21f9e93-sample.png)\n\n" + after[4..]);
    }

    [Test]
    public async Task After_discarding_kept_text_an_image_still_goes_at_the_end()
    {
        // U-43: Discard them focused the text with its cursor at the start, so the next image went
        // in there, glued to the first paragraph. The cursor is at the end now.
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fhello-world.md"));
        var body = Page.GetByLabel("Text (Markdown)");
        var text = await body.InputValueAsync();
        await body.FillAsync(text + "\nKept for later.");
        await Page.WaitForFunctionAsync("() => Object.keys(localStorage).some((key) => key.endsWith(':posts/hello-world.md') && localStorage.getItem(key).includes('Kept for later'))");
        await Page.ReopenAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discard", Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Discard them" }).ClickAsync();
        await Expect(body).ToBeFocusedAsync();
        await Expect(body).ToHaveValueAsync(text);

        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" }).ClickAsync();
        await dialog.GetByLabel("Description of the image (alt text)").FillAsync("A blue square");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();

        await Expect(body).ToHaveValueAsync(text + (text is [.., '\n'] ? "\n" : "\n\n") + "![A blue square](/media/b368a21f9e93-sample.png)\n\n");
    }

    [Test]
    public async Task The_media_picker_uploads_and_inserts_a_file()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });

        await dialog.Locator("input[type=file]").SetInputFilesAsync(new FilePayload { Name = "Reading List.txt", MimeType = "text/plain", Buffer = "Books to read."u8.ToArray() });
        await Expect(dialog.Locator(".chosen")).ToHaveTextAsync("Reading List.txt");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true }).ClickAsync();

        await Expect(dialog).ToBeHiddenAsync(new() { Timeout = UploadTimeout });
        await Expect(Page.GetByLabel("Text (Markdown)")).ToHaveValueAsync(new System.Text.RegularExpressions.Regex(@"^\[reading-list\.txt\]\(/media/[0-9a-f]{12}-reading-list\.txt\)\n\n$"));
    }

    [Test]
    public async Task A_pasted_image_opens_the_media_picker_with_it_chosen()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        var body = Page.GetByLabel("Text (Markdown)");
        await body.FillAsync("Before.");

        // What a browser sends for a pasted screenshot: a paste event carrying a file.
        await body.EvaluateAsync("""
            t => {
                const data = new DataTransfer();
                data.items.add(new File([new Uint8Array([137, 80, 78, 71])], "image.png", { type: "image/png" }));
                t.dispatchEvent(new ClipboardEvent("paste", { clipboardData: data, bubbles: true, cancelable: true }));
            }
            """);

        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.Locator(".chosen")).ToHaveTextAsync("image.png");
        await Expect(body).ToHaveValueAsync("Before.");

        // Dropping a file on the text does the same (it once did nothing: F-0045).
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Page.Locator(".md-panes").EvaluateAsync("""
            panes => {
                const data = new DataTransfer();
                data.items.add(new File(["notes"], "dropped.txt", { type: "text/plain" }));
                panes.dispatchEvent(new DragEvent("drop", { dataTransfer: data, bubbles: true, cancelable: true }));
            }
            """);
        await Expect(dialog.Locator(".chosen")).ToHaveTextAsync("dropped.txt");
    }

    [Test]
    public async Task The_media_picker_has_no_axe_violations()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        await Expect(Page.GetByRole(AriaRole.Dialog).Locator(".pick-grid button").First).ToBeVisibleAsync();
        await Page.ScreenshotAsync(new() { Path = Path.Combine(SiteFactory.SeedPath, "..", "artifacts", "screens", "media-picker-1280-light.png") });

        var results = await Page.RunAxe();

        await Assert.That(results.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task The_social_card_previews_only_stored_media_files()
    {
        await Page.OpenAsync(site.At("/admin/edit?path=posts%2Fnotes-on-static-rendering.md"));
        var card = Page.Locator("img.og-card");
        var image = Page.GetByLabel("Image", new() { Exact = true });

        await image.FillAsync("/media/b368a21f9e93-sample.png");
        await image.DispatchEventAsync("change");
        await Expect(card).ToHaveAttributeAsync("src", "/media/b368a21f9e93-sample.png");

        foreach (var other in new[] { "/media/../admin", "javascript:alert(1)", "https://example.com/a.png" })
        {
            await image.FillAsync(other);
            await image.DispatchEventAsync("change");
            await Expect(card).ToHaveAttributeAsync("src", new System.Text.RegularExpressions.Regex("^/og/[0-9a-f]{16}\\.png$"));
        }
    }

    [Test]
    public async Task The_media_page_opens_its_upload_and_asks_before_losing_a_chosen_file()
    {
        var asked = new List<string>();
        Page.Dialog += (_, dialog) =>
        {
            asked.Add(dialog.Type);
            _ = dialog.DismissAsync();
        };
        await Page.OpenAsync(site.At("/admin/media"));
        var open = Page.GetByRole(AriaRole.Button, new() { Name = "Upload a file" });
        var area = Page.Locator("form#upload");

        // F-0094: closed until asked for; Cancel closes it and clears it.
        await Expect(area).ToBeHiddenAsync();
        await open.ClickAsync();
        await Expect(area).ToBeVisibleAsync();
        await Expect(open).ToHaveAttributeAsync("aria-expanded", "true");
        await area.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(area).ToBeHiddenAsync();
        await Expect(open).ToBeFocusedAsync();

        // F-0095: a chosen file not uploaded yet asks before a reload; dismissed, the page stays.
        await open.ClickAsync();
        await Page.Locator("#file").SetInputFilesAsync(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));
        await Page.GetByRole(AriaRole.Link, new() { Name = "Refresh" }).ClickAsync();
        await Assert.That(asked).IsEquivalentTo(["beforeunload"]);
        await Expect(Page.Locator("form#upload .chosen")).ToHaveTextAsync("b368a21f9e93-sample.png");
    }

    [Test]
    public async Task Deleting_a_file_asks_in_a_dialog_and_keeps_the_lists_filter()
    {
        // A file of its own, so the other tests keep theirs.
        var text = Path.Combine(Path.GetTempPath(), $"dialog-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(text, "A file for the delete dialog.");
        await Page.OpenAsync(site.At("/admin/media"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload a file" }).ClickAsync();
        await Page.Locator("#file").SetInputFilesAsync(text);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Upload", Exact = true }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("uploaded="), new() { Timeout = UploadTimeout });
        await Page.OpenAsync(site.At("/admin/media?q=dialog-"));
        var name = await Page.Locator(".media-grid .name").Filter(new() { HasText = "dialog-" }).First.EvaluateAsync<string>("a => a.firstChild.textContent");
        File.Delete(text);

        // F-0096: Cancel leaves the filtered list as it was; Delete comes back to it.
        await Page.OpenAsync(site.At("/admin/media?q=dialog-"));
        var delete = Page.GetByRole(AriaRole.Link, new() { Name = $"Delete {name}" });
        await delete.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Alertdialog, new() { Name = $"Delete {name}" });
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog).ToHaveAccessibleDescriptionAsync(new System.Text.RegularExpressions.Regex("This deletes the file and its resized copies for good"));
        await Expect(dialog.GetByLabel($"Type the file's name, {name}, to confirm")).ToBeFocusedAsync();
        var axe = await Page.RunAxe();
        await dialog.GetByRole(AriaRole.Link, new() { Name = "Cancel" }).ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/media\\?q=dialog-$"));
        await Expect(delete).ToBeFocusedAsync();

        // The name to type has Copy beside it in the dialog too: its page's script doesn't run there.
        await Context.GrantPermissionsAsync(["clipboard-read", "clipboard-write"]);
        await delete.ClickAsync();
        await dialog.GetByRole(AriaRole.Button, new() { Name = $"Copy {name}" }).ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Status)).ToHaveTextAsync("Copied.");
        await Assert.That(await Page.EvaluateAsync<string>("() => navigator.clipboard.readText()")).IsEqualTo(name);
        await dialog.GetByLabel($"Type the file's name, {name}, to confirm").FillAsync(name);
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Delete permanently" }).ClickAsync();
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("/admin/media\\?q=dialog-&deleted="));
        await Expect(Page.GetByRole(AriaRole.Status).Filter(new() { HasText = "Deleted" })).ToContainTextAsync($"Deleted {name}.");
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task The_media_picker_filters_the_stored_files_by_name()
    {
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });

        // T-0131: 48 files at first, then more on request.
        await Expect(dialog.Locator(".count")).ToContainTextAsync("48 of ");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Show more" }).ClickAsync();
        await Expect(dialog.Locator(".count")).Not.ToContainTextAsync("48 of ");

        // F-0101: typing narrows the list; Enter doesn't insert.
        var filter = dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" });
        await filter.FillAsync("SAMPLE");
        await filter.PressAsync("Enter");
        await Expect(dialog).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png" })).ToBeVisibleAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "diagram.svg" })).ToBeHiddenAsync();
        await Expect(dialog.Locator(".count")).ToContainTextAsync("1 of ");
    }

    [Test]
    public async Task A_chosen_image_is_previewed_before_upload()
    {
        // T-0120: on the media page and in the editor's media picker.
        var png = Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png");
        await Page.OpenAsync(site.At("/admin/media"));
        await Page.Locator("#file").SetInputFilesAsync(png);
        await Expect(Page.Locator("label.drop img.preview")).ToHaveAttributeAsync("src", new System.Text.RegularExpressions.Regex("^data:image/png;base64,"));

        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await dialog.Locator("#media-picker-file").SetInputFilesAsync(png);
        await Expect(dialog.Locator("img.preview")).ToBeVisibleAsync();
        await dialog.GetByRole(AriaRole.Searchbox, new() { Name = "Filter the stored files by name" }).FillAsync("sample");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "sample.png", Exact = true }).ClickAsync();
        await Expect(dialog.Locator("img.preview")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task The_media_picker_scrolls_only_its_body()
    {
        // F-0052: the dialog and its body both had a scrollbar.
        await Page.SetViewportSizeAsync(1280, 700);
        await Page.OpenAsync(site.At("/admin/new/post"));
        await Page.GetByRole(AriaRole.Button, new() { Name = "Insert image or file" }).ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Insert image or file" });
        await Expect(dialog).ToBeVisibleAsync();

        var overflow = await dialog.EvaluateAsync<int>("d => d.scrollHeight - d.clientHeight");
        var body = await dialog.Locator(".picker-body").EvaluateAsync<bool>("b => b.scrollHeight > b.clientHeight");

        await Assert.That(overflow).IsLessThanOrEqualTo(0);
        await Assert.That(body).IsTrue();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Insert", Exact = true })).ToBeInViewportAsync();
    }
}
