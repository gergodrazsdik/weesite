using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Weesite.Content;
using Weesite.Web.Admin;
using Weesite.Web.Agents;

namespace Weesite.Web.Tests;

/// <summary>
/// The editor MCP tools and a public item's pending changes (ADR 0013, T-0201): an app's saves of a
/// public item wait in its pending copy, which publish_changes publishes and discard_changes drops.
/// Every test writes, so each starts its own site.
/// </summary>
internal sealed class McpPendingChangesTests
{
    private const string Path = "posts/hello-world.md";
    private const string Address = "/blog/hello-world";
    private const string Addition = "An addition, not public yet.";
    private static readonly string[] NotesTag = ["notes"];
    private static readonly string[] NoSuchTag = ["no-such-tag"];

    [Test]
    public async Task An_app_allowed_to_publish_schedules_changes_and_takes_the_time_off()
    {
        // T-0235: changes go public at a time, kept through saves; the Edit grant can't schedule.
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true);
        await using var edits = await McpEditorTests.ConnectAsync(site, choice: "edit");
        var opened = await GetAsync(mcp, Path);
        var saved = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition));
        var at = DateTimeOffset.UtcNow.AddDays(2).ToString("yyyy-MM-dd'T'HH:mm:00'Z'", System.Globalization.CultureInfo.InvariantCulture);

        var refused = await edits.CallToolAsync("schedule_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = saved.GetProperty("version").GetString(), ["at"] = at });
        var past = await mcp.CallToolAsync("schedule_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = saved.GetProperty("version").GetString(), ["at"] = "2026-01-01T08:00:00Z" });
        var scheduled = Json(await mcp.CallToolAsync("schedule_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = saved.GetProperty("version").GetString(), ["at"] = at }));
        var item = Json(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Path }));
        var cleared = Json(await mcp.CallToolAsync("schedule_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = scheduled.GetProperty("version").GetString(), ["at"] = "" }));
        var after = Json(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Path }));
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        await Assert.That(refused.IsError).IsTrue();
        await Assert.That(past.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(past)).Contains("The time is past");
        await Assert.That(scheduled.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(item.GetProperty("note").GetString()).Contains("scheduled to go public at " + at);
        await Assert.That(item.GetProperty("markdown").GetString()).Contains(Addition);
        await Assert.That(cleared.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(after.GetProperty("note").GetString()).IsEqualTo(EditorTools.PendingNote);
        await Assert.That(audit.Select(e => e.Action)).Contains("mcp-changes-scheduled").And.Contains("mcp-changes-unscheduled");
    }

    [Test]
    [Arguments("edit", false, false, false)]
    [Arguments(null, true, true, false)]
    [Arguments(null, true, false, true)]
    public async Task A_save_into_scheduled_changes_keeps_their_time_only_for_an_app_that_publishes_unasked(string? choice, bool publish, bool ask, bool keeps)
    {
        // F-0311, Q-0014: an app without publishing, or asked to ask first, mustn't have its text go
        // public on a schedule an editor set (or confirmed) for other text.
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: publish, choice: choice, ask: ask);
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var opened = (await editor.OpenAsync(Path, CancellationToken.None))!;
        var saved = (ContentSaved)await editor.SaveAsync(Path, opened.Draft with { Body = opened.Draft.Body + "\n\n" + Addition }, opened.ETag, 1, null, SaveMode.Pending, CancellationToken.None);
        await editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddDays(2), CancellationToken.None);
        var item = await GetAsync(mcp, Path);

        var tags = Json(await mcp.CallToolAsync("set_tags", new Dictionary<string, object?> { ["path"] = Path, ["remove"] = NoSuchTag }));
        var unchanged = (await editor.OpenForEditingAsync(Path, CancellationToken.None))!.ChangesAt;
        var edited = Json(await EditAsync(mcp, item.Version, Addition, "An addition an app made."));
        var after = (await editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        // Nothing changed, nothing to take the time off for.
        await Assert.That(tags.GetProperty("unchanged").GetBoolean()).IsTrue();
        await Assert.That(unchanged).IsNotNull();
        await Assert.That(edited.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(after.Draft.Body).Contains("An addition an app made.");
        if (keeps)
        {
            await Assert.That(after.ChangesAt).IsEqualTo(unchanged);
            await Assert.That(edited.GetProperty("note").GetString()).IsEqualTo(EditorTools.PendingNote);
            await Assert.That(audit.Select(e => e.Action)).DoesNotContain("mcp-changes-unscheduled");
        }
        else
        {
            await Assert.That(after.ChangesAt).IsNull();
            await Assert.That(edited.GetProperty("note").GetString()).EndsWith(publish ? EditorTools.UnscheduledAsk : EditorTools.UnscheduledEdits);
            await Assert.That(audit.Select(e => e.Action)).Contains("mcp-changes-saved").And.Contains("mcp-changes-unscheduled");
        }
    }

    [Test]
    [Arguments("edit", false, false, false)]
    [Arguments(null, true, true, false)]
    [Arguments(null, true, false, true)]
    public async Task An_edit_to_a_scheduled_item_keeps_its_time_only_for_an_app_that_publishes_unasked(string? choice, bool publish, bool ask, bool keeps)
    {
        // Q-0016: as Q-0014 for pending changes, an item scheduled for later goes public at its time
        // with what's saved, so an app that may not publish it unasked makes it a draft again.
        const string Scheduled = "posts/a-post-from-the-future.md";
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: publish, choice: choice, ask: ask);
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var json = Json(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Scheduled }));
        var time = (await editor.OpenAsync(Scheduled, CancellationToken.None))!.Draft.PublishAt;

        var tags = Json(await mcp.CallToolAsync("set_tags", new Dictionary<string, object?> { ["path"] = Scheduled, ["remove"] = NoSuchTag }));
        var edited = Json(await mcp.CallToolAsync("edit_item", new Dictionary<string, object?>
        {
            ["path"] = Scheduled,
            ["version"] = json.GetProperty("version").GetString(),
            ["edits"] = new[] { new Dictionary<string, object?> { ["old_text"] = "This post is scheduled.", ["new_text"] = "An app changed this post." } },
        }));
        var after = (await editor.OpenAsync(Scheduled, CancellationToken.None))!;
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        // Nothing changed, nothing to take the time off for.
        await Assert.That(tags.GetProperty("unchanged").GetBoolean()).IsTrue();
        await Assert.That(after.Draft.Body).Contains("An app changed this post.");
        if (keeps)
        {
            await Assert.That(after.Draft.Status).IsEqualTo(ContentStatus.Scheduled);
            await Assert.That(after.Draft.PublishAt).IsEqualTo(time);
            await Assert.That(audit.Select(e => e.Action)).DoesNotContain("mcp-status-draft");
        }
        else
        {
            await Assert.That(after.Draft.Status).IsEqualTo(ContentStatus.Draft);
            await Assert.That(after.Draft.PublishAt).IsNull();
            await Assert.That(edited.GetProperty("note").GetString()).IsEqualTo(publish ? EditorTools.UnscheduledItemAsk : EditorTools.UnscheduledItemEdits);
            await Assert.That(audit.Select(e => e.Action)).Contains("mcp-status-draft");
        }
    }

    [Test]
    public async Task Setting_a_scheduled_items_time_is_scheduling_not_an_edit()
    {
        // Q-0016's rule takes the time off a changed text, not off a new time an app sets (set_status).
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var opened = (await editor.OpenAsync("posts/a-post-from-the-future.md", CancellationToken.None))!;
        var later = opened.Draft.PublishAt!.Value.AddDays(1);

        var saved = await editor.SaveAsync(opened.Path, opened.Draft with { PublishAt = later }, opened.ETag, 1, null, SaveMode.PendingUnscheduled, CancellationToken.None);
        var after = (await editor.OpenAsync(opened.Path, CancellationToken.None))!;

        await Assert.That(saved is ContentSaved { Unscheduled: false }).IsTrue();
        await Assert.That(after.Draft.Status).IsEqualTo(ContentStatus.Scheduled);
        await Assert.That(after.Draft.PublishAt).IsEqualTo(later);
    }

    [Test]
    public async Task An_app_reads_the_published_version_and_compares_the_changes_with_it()
    {
        // T-0233: while changes wait, the published version is there to read and compare.
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: "edit");
        var opened = await GetAsync(mcp, Path);
        var none = await mcp.CallToolAsync("get_version_diff", new Dictionary<string, object?> { ["path"] = Path, ["from"] = "published" });
        await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition);

        var published = Json(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Path, ["published"] = true }));
        var diff = McpEditorTests.Text(await mcp.CallToolAsync("get_version_diff", new Dictionary<string, object?> { ["path"] = Path, ["from"] = "published" }));
        var saves = Json(await mcp.CallToolAsync("list_versions", new Dictionary<string, object?> { ["path"] = Path, ["changes"] = true }));
        var unknown = await mcp.CallToolAsync("get_version_diff", new Dictionary<string, object?> { ["path"] = Path, ["from"] = "v1", ["changes"] = true });

        await Assert.That(none.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(none)).Contains("has no changes waiting to be published");
        await Assert.That(published.GetProperty("markdown").GetString()).DoesNotContain(Addition);
        await Assert.That(published.GetProperty("version").GetString()).IsEqualTo(opened.Version);
        await Assert.That(published.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(published.GetProperty("note").GetString()).IsEqualTo(EditorTools.PublishedNote);
        await Assert.That(diff).Contains("+ " + Addition);
        // The test site's file store keeps no versions; Azure's lists the changes' saves.
        await Assert.That(saves.GetArrayLength()).IsEqualTo(0);
        await Assert.That(unknown.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(unknown)).Contains("take an ID from list_versions with changes: true");
    }

    [Test]
    public async Task An_apps_saves_of_a_public_item_wait_until_publish_changes_publishes_them()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true);
        using var visitor = site.Client(role: null);
        var opened = await GetAsync(mcp, Path);

        var updated = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition));
        var listed = Json(await mcp.CallToolAsync("list_items", new Dictionary<string, object?> { ["query"] = "hello" })).GetProperty("items").EnumerateArray().Single(i => i.GetProperty("path").GetString() == Path);
        var reopened = await GetAsync(mcp, Path);
        var edited = Json(await EditAsync(mcp, reopened.Version, Addition, Addition + " Edited."));
        var tagged = Json(await mcp.CallToolAsync("set_tags", new Dictionary<string, object?> { ["path"] = Path, ["add"] = NotesTag }));

        // Each save waits, and its version is the changes': the next save takes it.
        await Assert.That(updated.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(updated.GetProperty("status").GetString()).IsEqualTo("published");
        await Assert.That(updated.GetProperty("url").GetString()).IsEqualTo("http://localhost" + Address);
        await Assert.That(updated.GetProperty("note").GetString()).IsEqualTo(EditorTools.PendingNote);
        await Assert.That(updated.GetProperty("version").GetString()).IsNotEqualTo(opened.Version);
        await Assert.That(listed.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(reopened.Pending).IsTrue();
        await Assert.That(reopened.Version).IsEqualTo(updated.GetProperty("version").GetString());
        await Assert.That(reopened.Markdown).Contains(Addition);
        await Assert.That(edited.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(tagged.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        var page = await visitor.GetStringAsync(new Uri(Address, UriKind.Relative));
        await Assert.That(page).Contains("This is the sample site").And.DoesNotContain(Addition);
        await Assert.That(await File.ReadAllTextAsync(System.IO.Path.Combine(copy.Root, "content", "posts", "hello-world.md"))).DoesNotContain(Addition);

        // Published at an older version of the changes, it's a conflict; at theirs, they go public.
        var stale = await mcp.CallToolAsync("publish_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = reopened.Version });
        var version = tagged.GetProperty("version").GetString();
        var published = Json(await mcp.CallToolAsync("publish_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version }));
        var again = await mcp.CallToolAsync("publish_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = published.GetProperty("version").GetString() });

        await Assert.That(stale.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(stale)).Contains("Someone saved this item since the version you have");
        await Assert.That(published.GetProperty("pendingChanges").GetBoolean()).IsFalse();
        await Assert.That(published.GetProperty("status").GetString()).IsEqualTo("published");
        await Assert.That(await visitor.GetStringAsync(new Uri(Address, UriKind.Relative))).Contains(Addition + " Edited.");
        await Assert.That((await GetAsync(mcp, Path)).Pending).IsFalse();
        await Assert.That(again.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(again)).Contains("This item has no pending changes");
        await Assert.That(File.Exists(System.IO.Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsFalse();
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(20, CancellationToken.None);
        await Assert.That(audit.Count(e => e.Action == "mcp-changes-saved" && e.Target == Path + " (via Test app)")).IsEqualTo(3);
        await Assert.That(audit.Count(e => e.Action == "mcp-changes-published")).IsEqualTo(1);
        await Assert.That(audit.Any(e => e.Action is "mcp-item-saved" or "mcp-item-edited" or "mcp-tags-saved")).IsFalse();
        await Assert.That(AuditText.Action("mcp-changes-published")).IsEqualTo("Published changes (through an app)");
    }

    [Test]
    public async Task Edit_item_rebases_on_newer_changes()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: "edit");
        var opened = await GetAsync(mcp, Path);
        var first = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition));
        var version = first.GetProperty("version").GetString()!;

        var second = Json(await EditAsync(mcp, version, Addition, Addition + " Second."));
        var rebased = Json(await EditAsync(mcp, version, "summary: The first post of the sample site.", "summary: The first post, changed."));

        await Assert.That(second.GetProperty("rebased").GetBoolean()).IsFalse();
        await Assert.That(rebased.GetProperty("rebased").GetBoolean()).IsTrue();
        await Assert.That(rebased.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        var changes = await GetAsync(mcp, Path);
        await Assert.That(changes.Markdown).Contains(Addition + " Second.").And.Contains("The first post, changed.");
        await Assert.That(site.Services.GetRequiredService<ContentCatalogProvider>().Current.FindPost("hello-world")!.Summary).IsEqualTo("The first post of the sample site.");
    }

    [Test]
    public async Task Discard_changes_keeps_the_public_version_and_needs_edits_allowed()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: "edit");
        await using var drafts = await McpEditorTests.ConnectAsync(site);
        var opened = await GetAsync(mcp, Path);
        var version = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition)).GetProperty("version").GetString();

        var refused = await drafts.CallToolAsync("discard_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version });
        var stale = await mcp.CallToolAsync("discard_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = opened.Version });
        var discarded = Json(await mcp.CallToolAsync("discard_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version }));
        var none = await mcp.CallToolAsync("discard_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version });

        await Assert.That(refused.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(refused)).Contains("This app may write drafts only");
        await Assert.That(stale.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(stale)).Contains("Someone saved this item since the version you have");
        await Assert.That(discarded.GetProperty("pendingChanges").GetBoolean()).IsFalse();
        await Assert.That(discarded.GetProperty("version").GetString()).IsEqualTo(opened.Version);
        await Assert.That(none.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(none)).Contains("This item has no pending changes");
        var reopened = await GetAsync(mcp, Path);
        await Assert.That(reopened.Pending).IsFalse();
        await Assert.That(reopened.Markdown).DoesNotContain(Addition);
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(20, CancellationToken.None);
        await Assert.That(audit.Count(e => e.Action == "mcp-changes-discarded" && e.Target == Path + " (via Test app)")).IsEqualTo(1);
    }

    [Test]
    public async Task Unpublishing_takes_the_changes_as_the_drafts_text()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true);
        var opened = await GetAsync(mcp, Path);
        var version = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition)).GetProperty("version").GetString();

        // At the public version the changes would be left behind: a conflict.
        var stale = await StatusAsync(mcp, opened.Version, "draft");
        var unpublished = Json(await StatusAsync(mcp, version, "draft"));

        await Assert.That(stale.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(stale)).Contains("Someone saved this item since the version you have");
        await Assert.That(unpublished.GetProperty("status").GetString()).IsEqualTo("draft");
        await Assert.That(unpublished.GetProperty("pendingChanges").GetBoolean()).IsFalse();
        var stored = await File.ReadAllTextAsync(System.IO.Path.Combine(copy.Root, "content", "posts", "hello-world.md"));
        await Assert.That(stored).Contains(Addition).And.Contains("status: draft");
        await Assert.That(File.Exists(System.IO.Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsFalse();
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(20, CancellationToken.None);
        await Assert.That(audit.Count(e => e.Action == "mcp-status-draft")).IsEqualTo(1);
    }

    [Test]
    public async Task Set_status_published_on_a_public_item_leaves_its_changes_pending()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true);
        using var visitor = site.Client(role: null);
        var opened = await GetAsync(mcp, Path);
        var version = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition)).GetProperty("version").GetString();

        var published = Json(await StatusAsync(mcp, version, "published"));

        await Assert.That(published.GetProperty("unchanged").GetBoolean()).IsTrue();
        await Assert.That(published.GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(published.GetProperty("version").GetString()).IsEqualTo(version);
        await Assert.That(await visitor.GetStringAsync(new Uri(Address, UriKind.Relative))).DoesNotContain(Addition);
    }

    [Test]
    public async Task Publishing_changes_over_a_public_version_changed_since_is_refused()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true);
        var opened = await GetAsync(mcp, Path);
        var version = Json(await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition)).GetProperty("version").GetString()!;

        // An editor saves and publishes a fix in /admin meanwhile, at the public version.
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var current = (await editor.OpenAsync(Path, CancellationToken.None))!;
        var fixedNow = await editor.SaveAsync(Path, current.Draft with { Summary = "A fix made public meanwhile." }, current.ETag, 1, null, SaveMode.Publish, CancellationToken.None);
        var refused = await mcp.CallToolAsync("publish_changes", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version });

        await Assert.That(fixedNow).IsTypeOf<ContentSaved>();
        await Assert.That(refused.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(refused)).Contains("The public version of this item changed since its pending changes were started");
        await Assert.That(site.Services.GetRequiredService<ContentCatalogProvider>().Current.FindPost("hello-world")!.Summary).IsEqualTo("A fix made public meanwhile.");
        await Assert.That((await GetAsync(mcp, Path)).Version).IsEqualTo(version);
    }

    [Test]
    public async Task Previews_show_a_public_items_changes()
    {
        using var copy = new SiteCopy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: "edit");
        using var anyone = site.Client(role: null);
        var before = Json(await mcp.CallToolAsync("create_preview_link", new Dictionary<string, object?> { ["path"] = Path }));
        var opened = await GetAsync(mcp, Path);
        await UpdateAsync(mcp, opened.Version, opened.Markdown + "\n" + Addition);

        var preview = Json(await mcp.CallToolAsync("preview_item", new Dictionary<string, object?> { ["path"] = Path }));
        var link = Json(await mcp.CallToolAsync("create_preview_link", new Dictionary<string, object?> { ["path"] = Path }));
        var url = new Uri(link.GetProperty("url").GetString()!);
        using var page = await anyone.GetAsync(url);
        var html = await page.Content.ReadAsStringAsync();

        await Assert.That(before.GetProperty("url").GetString()).IsEqualTo("http://localhost" + Address);
        await Assert.That(preview.GetProperty("html").GetString()).Contains(Addition);
        // The admin's preview of the pending changes, not the public address.
        await Assert.That(preview.GetProperty("previewUrl").GetString()).EndsWith("?changes=1");
        await Assert.That(url.AbsolutePath).StartsWith(PreviewLinks.Prefix + "/");
        await Assert.That(link.GetProperty("note").GetString()).Contains("pending changes");
        await Assert.That(page.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(html).Contains(Addition).And.Contains("Preview of changes not published yet");
    }

    private static JsonElement Json(CallToolResult result) =>
        result.IsError == true ? throw new InvalidOperationException(McpEditorTests.Text(result)) : JsonElement.Parse(McpEditorTests.Text(result));

    private static async Task<(string Version, string Markdown, bool Pending)> GetAsync(McpClient mcp, string path)
    {
        var json = Json(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = path }));
        return (json.GetProperty("version").GetString()!, json.GetProperty("markdown").GetString()!, json.GetProperty("pendingChanges").GetBoolean());
    }

    private static async Task<CallToolResult> UpdateAsync(McpClient mcp, string version, string markdown) =>
        await mcp.CallToolAsync("update_item", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version, ["markdown"] = markdown });

    private static async Task<CallToolResult> EditAsync(McpClient mcp, string version, string oldText, string newText) =>
        await mcp.CallToolAsync("edit_item", new Dictionary<string, object?>
        {
            ["path"] = Path,
            ["version"] = version,
            ["edits"] = new[] { new Dictionary<string, object?> { ["old_text"] = oldText, ["new_text"] = newText } },
        });

    private static async Task<CallToolResult> StatusAsync(McpClient mcp, string? version, string status) =>
        await mcp.CallToolAsync("set_status", new Dictionary<string, object?> { ["path"] = Path, ["version"] = version, ["status"] = status });
}
