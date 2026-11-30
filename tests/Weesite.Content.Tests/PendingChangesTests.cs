using Azure.Storage.Blobs;
using Weesite.Content.Sources;
using Weesite.Tests;

namespace Weesite.Content.Tests;

/// <summary>
/// A public item's changes waiting in a pending copy beside it, to publish or discard (ADR 0013,
/// T-0201): what the public site shows, what the editor opens, and the conflicts.
/// </summary>
internal sealed class PendingChangesTests
{
    private const string Path = "posts/kept.md";

    private static ContentDraft Draft(string title, ContentStatus status = ContentStatus.Published, string slug = "kept") => new()
    {
        Title = title,
        Slug = slug,
        Date = new DateOnly(2026, 11, 9),
        Status = status,
        Body = $"Body of {title}.",
    };

    private static async Task<SaveOutcome> SaveAsync(TempSite site, ContentDraft draft, string? etag, SaveMode mode = SaveMode.Pending) =>
        await site.Editor.SaveAsync(Path, draft, etag, 1, null, mode, CancellationToken.None);

    // A published post, opened for editing.
    private static async Task<OpenedItem> PublishedAsync(TempSite site)
    {
        await site.Editor.SaveAsync(null, Draft("Public"), null, CancellationToken.None);
        return (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
    }

    [Test]
    public async Task A_public_items_changes_wait_and_the_site_shows_the_public_copy()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);

        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        await Assert.That(saved.Pending).IsTrue();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Public");
        await Assert.That(site.Catalog.PendingOf(Path)!.Title).IsEqualTo("Changed");
        await Assert.That(site.Catalog.AllItems.Count(i => i.SourcePath == Path)).IsEqualTo(1);
        await Assert.That(File.Exists(System.IO.Path.Combine(site.Root, "content", "pending", "posts", "kept.md"))).IsTrue();

        var again = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        await Assert.That(again.Pending).IsTrue();
        await Assert.That(again.ETag).IsEqualTo(saved.ETag);
        await Assert.That(again.Draft.Title).IsEqualTo("Changed");
        await Assert.That((await site.Editor.OpenAsync(Path, CancellationToken.None))!.Draft.Title).IsEqualTo("Public");
    }

    [Test]
    public async Task Saving_again_updates_the_changes_and_an_older_version_is_a_conflict()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var first = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        var second = (ContentSaved)await SaveAsync(site, Draft("Changed again"), first.ETag);
        var stale = await SaveAsync(site, Draft("From a tab opened before"), opened.ETag);
        var unchanged = (ContentSaved)await SaveAsync(site, Draft("Changed again"), second.ETag);

        await Assert.That(second.Pending).IsTrue();
        await Assert.That(stale).IsTypeOf<ContentConflict>();
        await Assert.That(unchanged.Unchanged).IsTrue();
        await Assert.That(site.Catalog.PendingOf(Path)!.Title).IsEqualTo("Changed again");
    }

    [Test]
    public async Task Publishing_the_changes_makes_them_public_with_a_redirect_from_the_old_slug()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Moved", slug: "moved"), opened.ETag);

        // The slug's change waits too: no redirect until it's public.
        await Assert.That(site.Catalog.FindPost("kept")).IsNotNull();
        await Assert.That(site.Catalog.FindPostRedirect("kept")).IsNull();

        var published = await site.Editor.PublishChangesAsync(Path, saved.ETag, null, CancellationToken.None);

        await Assert.That(published).IsTypeOf<ContentSaved>();
        await Assert.That(((ContentSaved)published).Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("moved")!.Title).IsEqualTo("Moved");
        await Assert.That(site.Catalog.FindPost("moved")!.Status).IsEqualTo(ContentStatus.Published);
        await Assert.That(site.Catalog.FindPostRedirect("kept")).IsEqualTo("moved");
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        await Assert.That(await site.Editor.PublishChangesAsync(Path, saved.ETag, null, CancellationToken.None)).IsTypeOf<ContentConflict>();
    }

    [Test]
    public async Task Save_and_publish_at_the_pending_version_takes_the_changes_public()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        var published = (ContentSaved)await SaveAsync(site, Draft("Changed and published"), saved.ETag, SaveMode.Publish);

        await Assert.That(published.Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Changed and published");
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task Discarding_the_changes_keeps_the_public_copy()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        await Assert.That(await site.Editor.DiscardChangesAsync(Path, opened.ETag, CancellationToken.None)).IsFalse();
        await Assert.That(await site.Editor.DiscardChangesAsync(Path, saved.ETag, CancellationToken.None)).IsTrue();

        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Public");
        await Assert.That((await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!.Pending).IsFalse();
    }

    [Test]
    public async Task Unpublishing_takes_the_changes_as_the_drafts_text()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        // A status change acts at once, even saved as pending changes.
        var unpublished = (ContentSaved)await SaveAsync(site, Draft("Changed", ContentStatus.Draft), saved.ETag);

        await Assert.That(unpublished.Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("kept")).IsNull();
        await Assert.That(site.Catalog.Unpublished.Single(i => i.SourcePath == Path).Title).IsEqualTo("Changed");
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task Changes_to_the_public_copy_since_are_a_conflict_but_its_status_isnt()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        // Its status alone, as the scheduled publishing saves a due item: not a change to the text.
        var restated = (ContentSaved)await site.Editor.SaveAsync(Path, opened.Draft with { Status = ContentStatus.Scheduled, PublishAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, opened.ETag, CancellationToken.None);
        await Assert.That(site.Catalog.PendingOf(Path)).IsNotNull();

        // The text: publishing the changes would undo it.
        var fixedPublic = (ContentSaved)await site.Editor.SaveAsync(Path, opened.Draft with { Body = "A fix made public meanwhile." }, restated.ETag, CancellationToken.None);
        var published = await site.Editor.PublishChangesAsync(Path, saved.ETag, null, CancellationToken.None);

        await Assert.That(fixedPublic.Pending).IsFalse();
        await Assert.That(published).IsEqualTo(new ContentConflict(PublicChanged: true));
        await Assert.That(site.Catalog.FindPost("kept")!.Markdown).Contains("A fix made public meanwhile.");
        await Assert.That(site.Catalog.PendingOf(Path)!.Title).IsEqualTo("Changed");

        // Compared and decided: publishing anyway replaces the fix.
        var anyway = (ContentSaved)await SaveAsync(site, Draft("Changed, with the fix") with { Body = "Body of Changed, with the fix." }, saved.ETag, SaveMode.PublishAnyway);
        await Assert.That(anyway.Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Changed, with the fix");
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task A_change_to_both_copies_keeps_the_changes_publishable()
    {
        // As replacing a medium does: the public copy and the pending changes both change.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed") with { Body = "Body of Changed, with /media/old.png in it." }, opened.ETag);
        static ContentDraft Point(ContentDraft draft) => draft with { Body = draft.Body.Replace("Body of", "The body of", StringComparison.Ordinal) };

        var outcome = await site.Editor.ChangeBothAsync(Path, Point, CancellationToken.None);
        var changes = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        var published = await site.Editor.PublishChangesAsync(Path, changes.ETag, null, CancellationToken.None);

        await Assert.That(outcome).IsTypeOf<ContentSaved>();
        await Assert.That(changes.ETag).IsNotEqualTo(saved.ETag);
        await Assert.That(changes.Draft.Body).IsEqualTo("The body of Changed, with /media/old.png in it.");
        await Assert.That(published).IsTypeOf<ContentSaved>();
        await Assert.That(site.Catalog.FindPost("kept")!.Markdown).Contains("The body of Changed");
    }

    [Test]
    public async Task A_change_to_both_copies_leaves_changes_already_behind_the_public_copy_behind()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        await site.Editor.SaveAsync(Path, opened.Draft with { Body = "A fix made public meanwhile." }, opened.ETag, CancellationToken.None);

        await site.Editor.ChangeBothAsync(Path, d => d with { Body = d.Body + " More." }, CancellationToken.None);
        var changes = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;

        await Assert.That(changes.ETag).IsNotEqualTo(saved.ETag);
        await Assert.That(await site.Editor.PublishChangesAsync(Path, changes.ETag, null, CancellationToken.None)).IsEqualTo(new ContentConflict(PublicChanged: true));
    }

    [Test]
    public async Task Changes_scheduled_keep_their_time_through_saves_and_publish_as_published()
    {
        // T-0235: the pending copy's own status is its changes' schedule.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        var at = DateTimeOffset.UtcNow.AddDays(1);
        at = at.AddTicks(-(at.Ticks % TimeSpan.TicksPerSecond));

        var scheduled = (ContentSaved)await site.Editor.ScheduleChangesAsync(Path, saved.ETag, at, CancellationToken.None);
        var again = (ContentSaved)await SaveAsync(site, Draft("Changed again"), scheduled.ETag);
        var reopened = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        var published = (ContentSaved)await site.Editor.PublishChangesAsync(Path, again.ETag, null, CancellationToken.None);

        await Assert.That(scheduled.Pending).IsTrue();
        await Assert.That(reopened.ChangesAt).IsEqualTo(at);
        await Assert.That(reopened.Draft.Status).IsEqualTo(ContentStatus.Published);
        await Assert.That(reopened.Draft.Title).IsEqualTo("Changed again");
        await Assert.That(published.Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("kept")!.Status).IsEqualTo(ContentStatus.Published);
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Changed again");
    }

    [Test]
    public async Task A_schedule_is_taken_away_and_a_past_time_or_an_unpublished_item_is_refused()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        var scheduled = (ContentSaved)await site.Editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddHours(2), CancellationToken.None);

        var past = await site.Editor.ScheduleChangesAsync(Path, scheduled.ETag, DateTimeOffset.UtcNow.AddMinutes(-1), CancellationToken.None);
        var stale = await site.Editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddHours(3), CancellationToken.None);
        var cleared = (ContentSaved)await site.Editor.ScheduleChangesAsync(Path, scheduled.ETag, null, CancellationToken.None);
        var draft = (ContentSaved)await site.Editor.SaveAsync(null, Draft("A draft", slug: "a-draft") with { Status = ContentStatus.Draft }, null, CancellationToken.None);
        var unpublished = await site.Editor.ScheduleChangesAsync(draft.Path, draft.ETag, DateTimeOffset.UtcNow.AddHours(2), CancellationToken.None);

        await Assert.That(past).IsTypeOf<ContentInvalid>();
        await Assert.That(stale).IsTypeOf<ContentConflict>();
        await Assert.That((await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!.ChangesAt).IsNull();
        await Assert.That(cleared.Pending).IsTrue();
        await Assert.That(unpublished).IsTypeOf<ContentInvalid>();
    }

    [Test]
    public async Task Undone_changes_drop_the_pending_copy()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        var undone = (ContentSaved)await SaveAsync(site, Draft("Public"), saved.ETag);

        await Assert.That(undone.Pending).IsFalse();
        await Assert.That(undone.ETag).IsEqualTo(opened.ETag);
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        // F-0320: said as dropped, not as nothing changed or as published.
        await Assert.That(undone.ChangesDropped).IsTrue();
        await Assert.That(undone.Unchanged).IsFalse();
    }

    [Test]
    public async Task Save_and_publish_of_the_public_text_at_the_changes_version_drops_them()
    {
        // F-0320: the changes are undone, not published.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);

        var undone = (ContentSaved)await SaveAsync(site, Draft("Public"), saved.ETag, SaveMode.Publish);

        await Assert.That(undone.ChangesDropped).IsTrue();
        await Assert.That(undone.ETag).IsEqualTo(opened.ETag);
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task A_restored_unpublished_save_of_scheduled_changes_keeps_the_item_published()
    {
        // F-0310: a save of the changes made while they were scheduled has their status, not the item's.
        using var site = new TempSite(inner => new QuirkyStore(inner));
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        var scheduled = (ContentSaved)await site.Editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None);
        var later = (ContentSaved)await SaveAsync(site, Draft("Changed again"), scheduled.ETag);
        var version = (await site.Editor.PendingRevisionsAsync(Path, CancellationToken.None)).Single(r => r.VersionId == "v2").VersionId;

        var restored = (await site.Editor.OpenRevisionAsync(Path, version, pending: true, CancellationToken.None))!;
        var again = (ContentSaved)await SaveAsync(site, restored, later.ETag);

        await Assert.That(restored.Status).IsEqualTo(ContentStatus.Published);
        await Assert.That(restored.PublishAt).IsNull();
        await Assert.That(restored.Title).IsEqualTo("Changed");
        await Assert.That(again.Pending).IsTrue();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Public");
        await Assert.That(site.Catalog.PendingOf(Path)!.Title).IsEqualTo("Changed");
        await Assert.That((await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!.ChangesAt).IsNotNull();
    }

    [Test]
    public async Task A_save_that_may_not_keep_a_schedule_takes_it_off_changed_changes()
    {
        // F-0311, Q-0014: an app without publishing, or with ask-first, doesn't publish on a schedule
        // someone set for other text; an unchanged save keeps it.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        var scheduled = (ContentSaved)await site.Editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None);
        var changes = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;

        var same = (ContentSaved)await SaveAsync(site, changes.Draft, scheduled.ETag, SaveMode.PendingUnscheduled);
        var kept = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!.ChangesAt;
        var edited = (ContentSaved)await SaveAsync(site, changes.Draft with { Body = "Edited by an app." }, scheduled.ETag, SaveMode.PendingUnscheduled);
        var after = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;

        await Assert.That(same.Unchanged).IsTrue();
        await Assert.That(same.Unscheduled).IsFalse();
        await Assert.That(kept).IsNotNull();
        await Assert.That(edited.Pending).IsTrue();
        await Assert.That(edited.Unscheduled).IsTrue();
        await Assert.That(after.ChangesAt).IsNull();
        await Assert.That(after.Draft.Body).IsEqualTo("Edited by an app.");
        await Assert.That(site.Catalog.PendingOf(Path)!.Status).IsEqualTo(ContentStatus.Published);
    }

    [Test]
    [Arguments(ContentStatus.Draft)]
    [Arguments(ContentStatus.Archived)]
    [Arguments(ContentStatus.Scheduled)]
    public async Task Taking_an_item_off_the_site_at_the_public_version_with_changes_waiting_is_a_conflict(ContentStatus status)
    {
        // F-0312: the changes would be left behind, to come back when it's public again.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        await SaveAsync(site, Draft("Changed"), opened.ETag);
        var off = opened.Draft with { Status = status, PublishAt = status == ContentStatus.Scheduled ? DateTimeOffset.UtcNow.AddDays(2) : null };

        var outcome = await site.Editor.SaveAsync(Path, off, opened.ETag, CancellationToken.None);
        var pending = await SaveAsync(site, off, opened.ETag);

        await Assert.That(outcome).IsEqualTo(new ContentConflict());
        await Assert.That(pending).IsEqualTo(new ContentConflict());
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Public");
        await Assert.That(site.Catalog.PendingOf(Path)!.Title).IsEqualTo("Changed");
    }

    [Test]
    public async Task Changes_left_by_a_failed_delete_are_logged_and_no_new_item_takes_them_up()
    {
        // F-0312: a new item at the same path would open the deleted item's changes as its own.
        QuirkyStore? store = null;
        using var site = new TempSite(inner => store = new QuirkyStore(inner));
        var opened = await PublishedAsync(site);
        await SaveAsync(site, Draft("Changed"), opened.ETag);
        store!.ThrowOnDelete[ContentPaths.PendingOf(Path)] = true;

        var deleted = await site.Editor.DeleteAsync(Path, opened.ETag, CancellationToken.None);
        var created = (ContentSaved)await site.Editor.SaveAsync(null, Draft("New"), null, CancellationToken.None);

        await Assert.That(deleted).IsTrue();
        await Assert.That(created.Path).IsEqualTo("posts/kept-2.md");
        await Assert.That((await site.Editor.OpenForEditingAsync(created.Path, CancellationToken.None))!.Pending).IsFalse();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("New");
    }

    [Test]
    public async Task A_pending_copy_left_holding_the_public_text_is_dropped_on_open_and_on_publish()
    {
        // F-0321: a publish whose delete failed leaves the copy behind; it holds no changes.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var file = System.IO.Path.Combine(site.Root, "content", "pending", "posts", "kept.md");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, opened.Draft.ToMarkdown());
        await site.LoadAsync();

        var reopened = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;

        await Assert.That(reopened.Pending).IsFalse();
        await Assert.That(reopened.ETag).IsEqualTo(opened.ETag);
        await Assert.That(File.Exists(file)).IsFalse();
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task Publishing_changes_already_public_is_unchanged_not_refused()
    {
        // F-0321: another replica wrote the public copy and hasn't deleted the pending one yet; the
        // public copy is no longer what the changes were based on, but it says what they say.
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        var changes = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        await File.WriteAllTextAsync(System.IO.Path.Combine(site.Root, "content", "posts", "kept.md"), changes.Draft.ToMarkdown());
        await site.LoadAsync();

        var published = await site.Editor.PublishChangesAsync(Path, saved.ETag, null, CancellationToken.None);

        await Assert.That(published).IsTypeOf<ContentSaved>();
        await Assert.That(((ContentSaved)published).Unchanged).IsTrue();
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Changed");
    }

    [Test]
    public async Task A_failed_delete_after_publishing_the_changes_still_reloads()
    {
        // F-0321: the publish stands; the copy left behind is dropped later.
        QuirkyStore? store = null;
        using var site = new TempSite(inner => store = new QuirkyStore(inner));
        var opened = await PublishedAsync(site);
        var saved = (ContentSaved)await SaveAsync(site, Draft("Changed"), opened.ETag);
        store!.ThrowOnDelete[ContentPaths.PendingOf(Path)] = true;

        var published = await site.Editor.PublishChangesAsync(Path, saved.ETag, null, CancellationToken.None);

        await Assert.That(published).IsTypeOf<ContentSaved>();
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Changed");

        store.ThrowOnDelete.Clear();
        await Assert.That((await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!.Pending).IsFalse();
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task A_change_to_both_copies_keeps_the_changes_base_when_the_copy_changed_meanwhile()
    {
        // F-0322: tried again from the start, the copy looked behind the public copy's own change.
        QuirkyStore? store = null;
        using var site = new TempSite(inner => store = new QuirkyStore(inner));
        var opened = await PublishedAsync(site);
        await SaveAsync(site, Draft("Changed"), opened.ETag);
        store!.FailNextWrite[ContentPaths.PendingOf(Path)] = true;
        static ContentDraft Point(ContentDraft draft) => draft with { Body = draft.Body.Replace("Body of", "The body of", StringComparison.Ordinal) };

        var outcome = await site.Editor.ChangeBothAsync(Path, Point, CancellationToken.None);
        var changes = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;

        await Assert.That(outcome).IsTypeOf<ContentSaved>();
        await Assert.That(changes.Draft.Body).IsEqualTo("The body of Changed.");
        await Assert.That(await site.Editor.PublishChangesAsync(Path, changes.ETag, null, CancellationToken.None)).IsTypeOf<ContentSaved>();
    }

    [Test]
    public async Task A_change_to_both_copies_says_when_only_the_changes_couldnt_follow()
    {
        // F-0322: the public copy saved, the pending copy changing under each try: tried again from
        // the start, the change would look made already and the copy's base would be lost.
        QuirkyStore? store = null;
        using var site = new TempSite(inner => store = new QuirkyStore(inner));
        var opened = await PublishedAsync(site);
        await SaveAsync(site, Draft("Changed"), opened.ETag);
        store!.FailWrites[ContentPaths.PendingOf(Path)] = true;
        static ContentDraft Point(ContentDraft draft) => draft with { Body = draft.Body.Replace("Body of", "The body of", StringComparison.Ordinal) };

        var outcome = await site.Editor.ChangeBothAsync(Path, Point, CancellationToken.None);

        await Assert.That(outcome).IsEqualTo(new ContentConflict(PublicSaved: true));
        await Assert.That(site.Catalog.FindPost("kept")!.Markdown).Contains("The body of");
    }

    [Test]
    public async Task Scheduling_changes_on_an_item_due_but_not_saved_as_published_says_so()
    {
        // F-0327: not "changed meanwhile".
        using var site = new TempSite();
        await site.Editor.SaveAsync(null, Draft("Due") with { Status = ContentStatus.Scheduled, PublishAt = DateTimeOffset.UtcNow.AddMinutes(-1) }, null, CancellationToken.None);
        var opened = (await site.Editor.OpenForEditingAsync(Path, CancellationToken.None))!;
        var saved = (ContentSaved)await SaveAsync(site, opened.Draft with { Title = "Due, changed" }, opened.ETag);

        var outcome = await site.Editor.ScheduleChangesAsync(Path, saved.ETag, DateTimeOffset.UtcNow.AddDays(1), CancellationToken.None);

        await Assert.That(saved.Pending).IsTrue();
        await Assert.That(outcome).IsEqualTo(new ContentInvalid(ContentEditor.DueNotPublished));
    }

    [Test]
    public async Task Drafts_and_new_items_save_in_place()
    {
        using var site = new TempSite();
        var created = (ContentSaved)await site.Editor.SaveAsync(null, Draft("Draft", ContentStatus.Draft), null, 1, null, SaveMode.Pending, CancellationToken.None);

        var saved = (ContentSaved)await SaveAsync(site, Draft("Draft, changed", ContentStatus.Draft), created.ETag);

        await Assert.That(created.Pending).IsFalse();
        await Assert.That(saved.Pending).IsFalse();
        await Assert.That(site.Catalog.Unpublished.Single().Title).IsEqualTo("Draft, changed");
        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
    }

    [Test]
    public async Task Deleting_an_item_deletes_its_changes()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);
        await SaveAsync(site, Draft("Changed"), opened.ETag);

        await Assert.That(await site.Editor.DeleteAsync(Path, opened.ETag, CancellationToken.None)).IsTrue();

        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        await Assert.That(Directory.EnumerateFiles(System.IO.Path.Combine(site.Root, "content"), "*.md", SearchOption.AllDirectories)).IsEmpty();
    }

    [Test]
    public async Task Media_the_changes_use_counts_as_the_items()
    {
        using var site = new TempSite();
        var opened = await PublishedAsync(site);

        await SaveAsync(site, Draft("Changed") with { Image = "/media/0123456789ab-photo.jpg", ImageAlt = "A photo" }, opened.ETag);

        await Assert.That(site.Catalog.UsesOf("0123456789ab-photo.jpg").Select(i => i.Title)).IsEquivalentTo(["Public"]);
    }

    [Test]
    [Category("containers")]
    public async Task Blob_store_keeps_what_a_pending_copy_is_based_on_and_lists_it()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var store = new BlobContentStore(new BlobServiceClient(azurite.GetConnectionString()));
        var item = await store.WriteAsync(Path, Draft("Public").ToMarkdown(), null, CancellationToken.None);

        var started = await store.WriteAsync(ContentPaths.PendingOf(Path), Draft("Changed").ToMarkdown(), null, "base-1", CancellationToken.None);
        var updated = await store.WriteAsync(ContentPaths.PendingOf(Path), Draft("Changed again").ToMarkdown(), started, "base-1", CancellationToken.None);
        var pending = await store.ReadAsync(ContentPaths.PendingOf(Path), CancellationToken.None);
        var files = await store.ReadContentAsync(CancellationToken.None);

        await Assert.That(item).IsNotNull();
        await Assert.That(updated).IsNotNull();
        await Assert.That(pending!.BasedOn).IsEqualTo("base-1");
        await Assert.That((await store.ReadAsync(Path, CancellationToken.None))!.BasedOn).IsNull();
        await Assert.That(files.Select(f => f.Path)).IsEquivalentTo([Path, ContentPaths.PendingOf(Path)]);
    }

    [Test]
    public async Task A_pending_copy_that_doesnt_parse_is_a_problem_not_an_item()
    {
        using var site = new TempSite();
        await PublishedAsync(site);
        var file = System.IO.Path.Combine(site.Root, "content", "pending", "posts", "kept.md");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "---\nstatus: nonsense\n---\nText.\n");

        await site.LoadAsync();

        await Assert.That(site.Catalog.PendingOf(Path)).IsNull();
        await Assert.That(site.Catalog.Problems.Single()).StartsWith("pending/posts/kept.md");
        await Assert.That(site.Catalog.FindPost("kept")!.Title).IsEqualTo("Public");
    }
}
