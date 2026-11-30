using System.Net;
using System.Text.RegularExpressions;

namespace Weesite.Web.Tests;

/// <summary>
/// The admin scripts' texts (T-0222): each page writes them from <c>AdminResource</c> as data
/// attributes on the element its script enhances, so the admin can be translated. A missing or
/// empty one would leave a button, label or message blank.
/// </summary>
[ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
internal sealed partial class AdminScriptTextsTests(SharedSite shared)
{
    private const string Post = "/admin/edit?path=posts%2Fhello-world.md";

    private static readonly string[] Picker =
    [
        "heading", "heading-image", "open-image", "close", "upload", "drop-label", "drop-hint", "alt-label", "alt-help", "stored",
        "files-one", "files", "count-of", "filter-placeholder", "filter", "more", "cancel", "insert", "use", "load-failed",
        "alt-filled", "alt-missing", "alt-kept", "alt-kept-none", "choose-first", "describe-first", "uploading", "signed-out",
        "upload-failed", "upload-offline",
    ];

    private static readonly string[] Copy = ["copied", "copy-failed"];

    public static IEnumerable<Func<(string Page, string Element, string[] Texts)>> Hosts()
    {
        yield return () => (Post, "ws-md-editor",
        [
            "formatting", "shortcut", "tool-bold", "tool-italic", "tool-heading", "tool-link", "tool-code", "tool-code-block", "tool-list",
            "tool-numbered", "tool-tasks", "tool-rule", "tool-table", "placeholder-bold", "placeholder-italic", "placeholder-heading",
            "placeholder-link", "placeholder-code", "placeholder-item", "placeholder-task", "layout-label", "layout-write", "layout-split",
            "layout-preview", "kind", "drop-hint", "live-preview", "signed-out", "too-often", "cancel", "insert", "table-title",
            "table-columns", "table-rows", "table-rows-help", "table-column", "code-title", "code-language", "code-languages", "code-help",
            "code-plain-text", "code-none", "code-none-status", "code-count", "kept-note", "kept-earlier", "kept-earlier-time",
            "kept-restore", "kept-discard", "kept-discard-question", "kept-discard-them", "kept-keep-them", "kept-discarded",
        ]);
        yield return () => (Post, "ws-media-picker for=\"body\"", Picker);
        yield return () => (Post, "ws-media-picker for=\"image\"", Picker);
        yield return () => ("/admin/new/post", "ws-media-picker for=\"body\"", Picker);
        yield return () => (Post, "ws-tag-input", ["label", "placeholder", "added", "removed", "remove"]);
        yield return () => (Post, "div class=\"changed-elsewhere\"", ["changed", "unsaved", "deleted", "load-saved", "open-saved", "versions", "new-tab"]);
        yield return () => ("/admin/theme", "ws-theme-editor",
        [
            "picker", "preview", "light", "dark", "sample-text", "sample-link", "sample-code", "sample-muted", "sample-card", "minimum",
            "pass", "fail", "summary-pass", "summary-fail",
        ]);
        yield return () => ("/admin/menu", "ws-menu-editor", ["move-up-named", "move-down-named", "move-up-item", "move-down-item", "drag", "position", "remove", "remove-named", "remove-item", "removed"]);
        // The analytics page (T-0228): the update line and the loading section on the page, the per-day
        // dialog and the tabs in the report the script loads into it.
        yield return () => ("/admin/analytics", "p class=\"analytics-refresh\"", ["updated", "paused", "pause", "resume", "refresh-failed"]);
        yield return () => ("/admin/analytics", "section class=\"analytics loading\"", ["report", "failed"]);
        yield return () => ("/admin/analytics/report?days=7", "details class=\"as-table\"", ["dialog-title", "close"]);
        yield return () => ("/admin/analytics/report?days=7", "div class=\"report-lists\"", ["tabs"]);
        yield return () => ("/admin/posts", "div class=\"admin\"", ["confirm-cancel"]);
        yield return () => ("/admin/media", "p id=\"copy-status\"", Copy);
        yield return () => ("/admin/reset", "p class=\"copy-status\"", Copy);
        yield return () => ("/admin/delete?path=posts%2Fnotes-on-static-rendering.md", "p class=\"copy-status\"", Copy);
        yield return () => ("/admin/media/delete?name=06bd645d47dc-lake-trail.jpg", "p class=\"copy-status\"", Copy);
        yield return () => ("/admin/export?path=posts%2Fnotes-on-static-rendering.md", "span class=\"copy-status\"",
            [.. Copy, "copied-rich", "copy-rich-failed", "footer-on", "footer-off"]);
    }

    [Test]
    [MethodDataSource(nameof(Hosts))]
    public async Task A_script_finds_its_texts_on_its_element(string page, string element, string[] texts)
    {
        using var admin = AdminClient(shared.Factory);
        var html = await admin.GetStringAsync(new Uri(page, UriKind.Relative));
        var tag = Regex.Match(html, $"<{Regex.Escape(element)}[^>]*>", RegexOptions.NonBacktracking);

        await Assert.That(tag.Success).IsTrue().Because($"<{element}> on {page}");
        var attributes = Attribute().Matches(tag.Value).ToDictionary(m => m.Groups[1].Value, m => WebUtility.HtmlDecode(m.Groups[2].Value), StringComparer.Ordinal);
        var missing = texts.Where(name => string.IsNullOrWhiteSpace(attributes.GetValueOrDefault($"data-{name}"))).ToList();
        await Assert.That(missing).IsEmpty().Because($"<{element}> on {page}");
    }

    [Test]
    public async Task The_english_texts_are_the_ones_the_scripts_showed()
    {
        // No visible change (T-0222): a sample of what moved, as the scripts wrote it before.
        using var admin = AdminClient(shared.Factory);
        var edit = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(Post, UriKind.Relative)));
        var theme = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/theme", UriKind.Relative)));
        var menu = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/menu", UriKind.Relative)));

        await Assert.That(edit).Contains("data-tool-bold=\"Bold\"");
        await Assert.That(edit).Contains("data-shortcut=\"{0} (Ctrl+{1})\"");
        await Assert.That(edit).Contains("data-table-column=\"Column {0}\"");
        await Assert.That(edit).Contains("data-placeholder-code=\"code\"");
        await Assert.That(edit).Contains("data-alt-kept=\"Your description stays. {0} was uploaded with: “{1}”.\"");
        await Assert.That(edit).Contains("data-placeholder=\"add tag…\"");
        await Assert.That(theme).Contains("data-sample-text=\"Body text with {0} and {1}.\"");
        await Assert.That(menu).Contains("data-position=\"{0}: position {1} of {2}\"");
        await Assert.That(menu).Contains("data-move-up-named=\"Move {0} up\"");
        await Assert.That(menu).Contains("data-move-down-item=\"Move item {0} down\"");
    }

    [Test]
    public async Task Every_copy_status_region_has_its_texts()
    {
        // clipboard.js says the outcome in the region a page gives it, in that region's words.
        var components = Path.Combine(Weesite.Tests.RepoPaths.Root, "src", "Weesite.Web", "Components");
        var missing = Directory.EnumerateFiles(components, "*.razor", SearchOption.AllDirectories)
            .SelectMany(file => File.ReadLines(file).Select((text, at) => (File: Path.GetFileName(file), Line: at + 1, Text: text)))
            .Where(line => CopyStatus().IsMatch(line.Text)
                && !(line.Text.Contains("data-copied=\"@T[", StringComparison.Ordinal) && line.Text.Contains("data-copy-failed=\"@T[", StringComparison.Ordinal)))
            .Select(line => $"{line.File}:{line.Line}")
            .ToList();

        await Assert.That(missing).IsEmpty();
    }

    [GeneratedRegex(@"\s([a-z][a-z0-9-]*)=""([^""]*)""", RegexOptions.NonBacktracking)]
    private static partial Regex Attribute();

    [GeneratedRegex(@"(class=""[^""]*\bcopy-status\b|id=""copy-status"")", RegexOptions.NonBacktracking)]
    private static partial Regex CopyStatus();
}
