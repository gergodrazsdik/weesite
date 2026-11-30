using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Weesite.Content.Sources;

namespace Weesite.Content;

/// <summary>What happened to a save: <see cref="ContentSaved"/>, <see cref="ContentConflict"/> or <see cref="ContentInvalid"/>.</summary>
public closed record SaveOutcome;

/// <summary>The item was saved.</summary>
/// <param name="Path">Its path in the content store.</param>
/// <param name="ETag">Its new ETag, for the next save.</param>
/// <param name="Unchanged">Whether the stored file already had this text, so nothing was written and no version was made.</param>
/// <param name="Pending">Whether the changes wait in the item's pending copy (ADR 0013), and <paramref name="ETag"/> is that copy's.</param>
/// <param name="ChangesDropped">
/// Whether the save undid a public item's pending changes: what it saved is the public text, so the
/// pending copy was deleted and the public copy stays as it was (ADR 0013, F-0320). Not
/// <paramref name="Unchanged"/>: the changes are gone.
/// </param>
/// <param name="Unscheduled">
/// Whether the save took the time off pending changes that were scheduled to go public
/// (<see cref="SaveMode.PendingUnscheduled"/>, Q-0014): they wait for someone to publish them. Not
/// <paramref name="Pending"/>: a scheduled item that wasn't public yet, now a draft (Q-0016).
/// </param>
public sealed record ContentSaved(string Path, string ETag, bool Unchanged = false, bool Pending = false, bool ChangesDropped = false, bool Unscheduled = false) : SaveOutcome;

/// <summary>Someone saved the item since it was opened; nothing was written.</summary>
/// <param name="PublicChanged">
/// Whether it's the public copy that changed since the pending changes were started (ADR 0013):
/// publishing them would undo that change.
/// </param>
/// <param name="PublicSaved">
/// Whether the public copy was saved and only its pending changes couldn't follow
/// (<see cref="ContentEditor.ChangeBothAsync"/>, F-0322): tried again from the start, the change
/// would look made already, and the pending copy's base would be lost.
/// </param>
public sealed record ContentConflict(bool PublicChanged = false, bool PublicSaved = false) : SaveOutcome;

/// <summary>The draft isn't valid; nothing was written.</summary>
/// <param name="Message">What's wrong.</param>
/// <param name="Field">The field it's about, if one, for the editor to mark (T-0209).</param>
public sealed record ContentInvalid(string Message, ContentField Field = ContentField.None) : SaveOutcome;

/// <summary>An item opened for editing.</summary>
/// <param name="Path">Its path in the content store.</param>
/// <param name="Draft">Its fields.</param>
/// <param name="ETag">The version opened, for the conflict check on save.</param>
/// <param name="Pending">Whether it's the item's pending copy that was opened (ADR 0013), and <paramref name="ETag"/> is that copy's.</param>
/// <param name="ChangesAt">When the pending changes are scheduled to go public (T-0235); null when they wait for someone to publish them.</param>
public sealed record OpenedItem(string Path, ContentDraft Draft, string ETag, bool Pending = false, DateTimeOffset? ChangesAt = null);

/// <summary>How a save treats an item visitors can see now (ADR 0013).</summary>
public enum SaveMode
{
    /// <summary>
    /// The changes go public at once ("Save and publish"), as every save did before pending
    /// copies. Saved at the pending copy's ETag, the pending changes go too, and the copy is deleted.
    /// </summary>
    Publish,

    /// <summary>
    /// A public item's changes wait in its pending copy, and the public site doesn't change
    /// ("Save"). A status change that takes the item off the site acts at once, and takes the
    /// changes with it. Other items save in place.
    /// </summary>
    Pending,

    /// <summary>
    /// As <see cref="Publish"/>, even when the public copy changed since the pending changes were
    /// started (<see cref="ContentConflict.PublicChanged"/>): the editor has compared them, and
    /// what's saved replaces that change.
    /// </summary>
    PublishAnyway,

    /// <summary>
    /// As <see cref="Pending"/>, but a save that changes pending changes scheduled to go public at a
    /// time takes the time off: they wait for someone to publish them (Q-0014,
    /// <see cref="ContentSaved.Unscheduled"/>). For a writer that may not publish unasked, such as an
    /// MCP app without the publishing grant or with ask-first: its text mustn't go public on a
    /// schedule someone set for other text. The same for a scheduled item that isn't public yet: a
    /// save that changes its text makes it a draft again (Q-0016).
    /// </summary>
    PendingUnscheduled,
}

/// <summary>
/// Told about each post or page a save or delete changed (T-0146), after it's written and loaded:
/// the item as it was and as it is now, either null when there was or is none. Unchanged saves
/// aren't changes. Mustn't throw or wait: it runs at the end of the save.
/// </summary>
public interface IContentChanges
{
    /// <summary>An item changed.</summary>
    /// <param name="before">The item before, or null for a new one.</param>
    /// <param name="after">The item now, or null when it was deleted.</param>
    void Changed(ContentItem? before, ContentItem? after);
}

/// <summary>
/// Opens and saves posts and pages for the editor (ADR 0005). A save is checked by the same parser
/// the public site uses, keeps slugs unique, turns a changed slug of a public item into a redirect,
/// writes only if nobody saved meanwhile (ETag), bumps the version marker for other replicas and
/// reloads this one at once. A file keeps the path it was created with, so its revisions stay one
/// history when its slug changes. An item visitors can see can keep its changes in a pending copy
/// beside it, to publish or discard later (ADR 0013, <see cref="SaveMode.Pending"/>).
/// </summary>
public sealed partial class ContentEditor(
    IContentStore store,
    ContentCatalogProvider content,
    ContentReloader reloader,
    TimeProvider time,
    Markdown.MarkdownRenderer renderer,
    IEnumerable<IContentChanges> changes,
    ILogger<ContentEditor> logger)
{
    /// <summary>
    /// Why a scheduled item whose time has come can't have its changes scheduled yet (F-0327): it's
    /// public, but saved as published only by the scheduled publishing's next check.
    /// </summary>
    public const string DueNotPublished =
        "The item's own publish time has just come, and it isn't saved as published yet: that happens within a minute. Try scheduling the changes again then.";

    /// <summary>Opens an item: its own file, the public copy when it has pending changes.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The item, or null when there's none or it doesn't parse.</returns>
    public async Task<OpenedItem?> OpenAsync(string path, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path))
        {
            return null;
        }

        var file = await store.ReadAsync(path, cancellationToken);
        if (file is null || ContentDraft.Read(path, file.Text).Item is not { } item)
        {
            return null;
        }

        return new OpenedItem(path, ContentDraft.From(item), file.ETag);
    }

    /// <summary>
    /// Opens an item for editing (ADR 0013): its pending changes when it's public and has some,
    /// with the public copy's status, else the item itself.
    /// </summary>
    /// <param name="path">Its path.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The item, or null when there's none or it doesn't parse.</returns>
    /// <remarks>
    /// A pending copy that says what the public copy says, left by a publish whose delete failed
    /// (ADR 0013), holds no changes: it's deleted, and the item opens as itself (F-0321).
    /// </remarks>
    public Task<OpenedItem?> OpenForEditingAsync(string path, CancellationToken cancellationToken) =>
        OpenEditableAsync(path, dropLeftOver: true, cancellationToken);

    private async Task<OpenedItem?> OpenEditableAsync(string path, bool dropLeftOver, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path)
            || await store.ReadAsync(path, cancellationToken) is not { } file
            || ContentDraft.Read(path, file.Text).Item is not { } stored)
        {
            return null;
        }

        var opened = new OpenedItem(path, ContentDraft.From(stored), file.ETag);
        var language = content.Current.Site.Language;
        if (ContentParser.Parse(path, opened.Draft.ToMarkdown(), language).Item is not { } item || !item.IsPublicAt(time.GetUtcNow())
            || await store.ReadAsync(ContentPaths.PendingOf(path), cancellationToken) is not { } pending
            || ContentDraft.Read(path, pending.Text).Item is not { } changes)
        {
            return opened;
        }

        if (dropLeftOver && SameContent(path, file.Text, pending.Text))
        {
            await DropPendingAsync(path, pending, cancellationToken);
            return opened;
        }

        // The copy's own status says when its changes go public (T-0235): scheduled with a time, or
        // published when someone publishes them. The form shows the item's.
        var at = changes.Status == ContentStatus.Scheduled && opened.Draft.Status == ContentStatus.Published ? changes.PublishAt : null;
        return new OpenedItem(path, ContentDraft.From(changes) with { Status = opened.Draft.Status, PublishAt = opened.Draft.PublishAt }, pending.ETag, Pending: true, ChangesAt: at);
    }

    /// <summary>Saves a draft.</summary>
    /// <param name="path">The item's path, or null for a new item.</param>
    /// <param name="draft">The fields.</param>
    /// <param name="etag">The ETag it was opened at; ignored for a new item.</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>What happened.</returns>
    public Task<SaveOutcome> SaveAsync(string? path, ContentDraft draft, string? etag, CancellationToken cancellationToken) =>
        SaveAsync(path, draft, etag, 1, cancellationToken);

    /// <summary>Saves a draft, naming lines as the file the editor sent counts them.</summary>
    /// <param name="path">The item's path, or null for a new item.</param>
    /// <param name="draft">The fields.</param>
    /// <param name="etag">The ETag it was opened at; ignored for a new item.</param>
    /// <param name="firstLine">The line the text starts on in what the editor sent: 1 for the text alone, after the front matter for a whole file.</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>What happened.</returns>
    public Task<SaveOutcome> SaveAsync(string? path, ContentDraft draft, string? etag, int firstLine, CancellationToken cancellationToken) =>
        SaveAsync(path, draft, etag, firstLine, null, cancellationToken);

    /// <summary>Saves a draft for an editor who may change only some items.</summary>
    /// <param name="path">The item's path, or null for a new item.</param>
    /// <param name="draft">The fields.</param>
    /// <param name="etag">The ETag it was opened at; ignored for a new item.</param>
    /// <param name="firstLine">The line the text starts on in what the editor sent: 1 for the text alone, after the front matter for a whole file.</param>
    /// <param name="mayEdit">
    /// Whether the editor may change another item; null for every item. A slug taken by an item they
    /// may not change doesn't name it, and an earlier slug of such an item, which redirects to it,
    /// isn't theirs to take (T-0177).
    /// </param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>What happened.</returns>
    public Task<SaveOutcome> SaveAsync(string? path, ContentDraft draft, string? etag, int firstLine, Func<ContentItem, bool>? mayEdit, CancellationToken cancellationToken) =>
        SaveAsync(path, draft, etag, firstLine, mayEdit, SaveMode.Publish, cancellationToken);

    /// <summary>Saves a draft, publishing a public item's changes or keeping them pending (ADR 0013).</summary>
    /// <param name="path">The item's path, or null for a new item.</param>
    /// <param name="draft">The fields.</param>
    /// <param name="etag">
    /// The ETag it was opened at: the pending copy's when the editor opened that
    /// (<see cref="OpenForEditingAsync"/>), else the item's; ignored for a new item.
    /// </param>
    /// <param name="firstLine">The line the text starts on in what the editor sent: 1 for the text alone, after the front matter for a whole file.</param>
    /// <param name="mayEdit">Whether the editor may change another item; null for every item (T-0177).</param>
    /// <param name="mode">Whether a public item's changes go public now or wait in its pending copy.</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>What happened.</returns>
    public async Task<SaveOutcome> SaveAsync(string? path, ContentDraft draft, string? etag, int firstLine, Func<ContentItem, bool>? mayEdit, SaveMode mode, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var catalog = content.Current;
        var now = time.GetUtcNow();
        draft = draft with
        {
            Slug = draft.Slug.Trim(),
            Tags = [.. draft.Tags.Select(t => t.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal)],
        };

        if (path is not null && !ContentPaths.IsValid(path))
        {
            return new ContentInvalid("That isn't a post's or page's file.");
        }

        StoredFile? current = null;
        ContentItem? before = null;
        StoredFile? pending = null;
        var toPending = false;
        var unscheduled = false;
        if (path is not null)
        {
            current = await store.ReadAsync(path, cancellationToken);
            if (current is null)
            {
                return new ContentInvalid("The item no longer exists.");
            }

            before = ContentParser.Parse(path, current.Text, catalog.Site.Language).Item;
            if (before is not null && before.IsPublicAt(now))
            {
                // A public item's changes wait in its pending copy, unless they take it off the
                // site: a status change acts at once (ADR 0013). The copy keeps the item's status.
                pending = await store.ReadAsync(ContentPaths.PendingOf(path), cancellationToken);
                if (pending is not null && SameContent(path, current.Text, pending.Text))
                {
                    // A copy left holding what's public already, by a publish whose delete failed or
                    // that another replica is between the writes of: it holds no changes, and opened
                    // at its ETag is opened at the public copy's (F-0321).
                    await DropPendingAsync(path, pending, cancellationToken);
                    etag = etag == pending.ETag ? current.ETag : etag;
                    pending = null;
                }

                var staysPublic = draft.Status == ContentStatus.Published || (draft.Status == ContentStatus.Scheduled && draft.PublishAt <= now);
                if (!staysPublic && pending is not null && etag != pending.ETag)
                {
                    // Off the site, the item takes its pending changes as its text (ADR 0013): saved at
                    // a version without them, they'd be left behind, to come back when it's public
                    // again. Reloaded, the editor shows them (F-0312).
                    return new ContentConflict();
                }

                toPending = mode is SaveMode.Pending or SaveMode.PendingUnscheduled && staysPublic;
                if (toPending)
                {
                    // The copy's status is its changes': when they're scheduled, they stay so (T-0235).
                    var scheduled = pending is not null && ContentDraft.Read(path, pending.Text).Item is { Status: ContentStatus.Scheduled, PublishAt: { } at } && before.Status == ContentStatus.Published ? at : (DateTimeOffset?)null;
                    draft = draft with { Status = scheduled is null ? ContentStatus.Published : ContentStatus.Scheduled, PublishAt = scheduled };
                }
            }

            // A scheduled item that isn't public yet goes public at its time with what's saved. A
            // writer that may not publish unasked, changing its text, takes the time off, so its
            // text doesn't go out on a schedule set for other text (Q-0016). Setting the status or
            // the time itself is scheduling, not this; a save that changes nothing keeps it.
            if (mode == SaveMode.PendingUnscheduled && before is { Status: ContentStatus.Scheduled } && !before.IsPublicAt(now)
                && draft.Status == ContentStatus.Scheduled && draft.PublishAt == before.PublishAt && !SameText(path, current.Text, draft.ToMarkdown()))
            {
                draft = draft with { Status = ContentStatus.Draft, PublishAt = null };
                unscheduled = true;
            }

            // A public item's old slug keeps working as a redirect, from when the change goes public.
            if (!toPending && before is not null && before.Slug != draft.Slug && before.IsPublicAt(now) && !before.IsSpecial && draft.Slug.Length > 0)
            {
                draft = draft with { RedirectFrom = [.. draft.RedirectFrom, before.Slug] };
            }
        }

        draft = draft with { RedirectFrom = [.. draft.RedirectFrom.Where(s => s != draft.Slug).Distinct(StringComparer.Ordinal)] };
        // As the editor's counter says: search engines show about 160 characters (F-0125).
        if (draft.Summary?.Length > ContentDraft.MaxSummaryLength)
        {
            return new ContentInvalid($"The summary can be at most {ContentDraft.MaxSummaryLength} characters; this one has {draft.Summary.Length}. Search engines and feeds show about that many.", ContentField.Summary);
        }

        if (draft.Body.Length > ContentDraft.MaxBodyLength)
        {
            return new ContentInvalid($"The text can be at most {ContentDraft.MaxBodyLength:N0} characters; this one has {draft.Body.Length:N0}. Split it into parts.", ContentField.Body);
        }

        // An item that has more from before keeps them until edited (a status change still saves),
        // but no save adds one past the limit.
        var tags = draft.Tags.Distinct(StringComparer.Ordinal).Count();
        if (tags > ContentDraft.MaxTags && !(before is not null && draft.Tags.All(before.Tags.Contains)))
        {
            return new ContentInvalid($"An item can have at most {ContentDraft.MaxTags} tags; this one has {tags}. Keep the ones that say most about it.", ContentField.Tags);
        }

        if (draft.Slug.Length > Slugs.MaxLength)
        {
            return new ContentInvalid($"The slug can be at most {Slugs.MaxLength} characters long; this one has {draft.Slug.Length}.", ContentField.Slug);
        }

        var reserved = draft.Kind == ContentKind.Page ? Slugs.Reserved : Slugs.ReservedForPosts;
        if (reserved.Contains(draft.Slug) && !(before?.Slug == draft.Slug && Slugs.SpecialAddresses.Contains(draft.Slug)))
        {
            return new ContentInvalid($"The slug '{draft.Slug}' is reserved for the site.", ContentField.Slug);
        }

        var target = path ?? await NewPathAsync(draft, catalog, cancellationToken);
        if (target is null)
        {
            return new ContentInvalid($"The slug '{draft.Slug}' was used by an item saved a moment ago on another server; choose another, or reload to see it.", ContentField.Slug);
        }

        var text = draft.ToMarkdown();
        var parsed = ContentParser.Parse(target, text, catalog.Site.Language);
        if (parsed.Error is { } error)
        {
            return new ContentInvalid(ContentParser.Reason(error), parsed is ParseFailure failed ? failed.Field : ContentField.None);
        }

        // Every image needs a description (brief, Images and attachments).
        // The text as it's stored, so the load after the save finds it rendered (T-0177); the lines
        // problems name stay the draft's, blank lines at its start included.
        var body = draft.Body.Replace("\r\n", "\n", StringComparison.Ordinal);
        var skipped = body.AsSpan(0, body.Length - body.TrimStart().Length).Count('\n');
        var missingAlt = renderer.Render(parsed.Item!.Markdown, catalog.Media, firstLine + skipped).MissingAlt;
        if (missingAlt.Count > 0)
        {
            return new ContentInvalid($"Every image needs a description (alt text) in its brackets: ![what it shows](/media/...). Missing: {string.Join("; ", missingAlt)}.", ContentField.Body);
        }

        var others = catalog.Posts.Concat(catalog.Pages).Concat(catalog.Unpublished).Where(i => i.Kind == draft.Kind && i.SourcePath != target).ToList();
        var taken = draft.Slug.Length == 0 ? null : others.FirstOrDefault(i => i.Slug == draft.Slug);
        if (taken is not null)
        {
            return new ContentInvalid(mayEdit is null || mayEdit(taken)
                ? $"The slug '{draft.Slug}' is already used by \"{taken.Title}\"."
                : $"The slug '{draft.Slug}' is already used by another item.", ContentField.Slug);
        }

        // An earlier slug keeps leading to the item that had it: only an editor who may change that
        // item takes the address over (T-0177).
        if (draft.Slug.Length > 0 && mayEdit is not null
            && others.FirstOrDefault(i => i.PreviousSlugs.Contains(draft.Slug, StringComparer.Ordinal)) is { } holder && !mayEdit(holder))
        {
            return new ContentInvalid($"The slug '{draft.Slug}' still leads to another item, which had it before; choose another.", ContentField.Slug);
        }

        if (toPending)
        {
            return await SavePendingAsync(target, draft, etag, current!, pending, keepSchedule: mode != SaveMode.PendingUnscheduled, cancellationToken);
        }

        // Saved at the pending copy's ETag, the pending changes go public with this save, provided
        // the public copy is still what they were started from (ADR 0013). A copy that held what's
        // public already was dropped above (F-0321).
        var publishing = pending is not null && pending.ETag == etag && current is not null;
        if (publishing && mode != SaveMode.PublishAnyway && pending!.BasedOn is { } basedOn && basedOn != BaseOf(target, current!.Text))
        {
            return new ContentConflict(PublicChanged: true);
        }

        // The version opened already says this: a write would only add a version that's the same as
        // the last, and an audit entry for nothing (F-0174). At an older ETag it's still a conflict,
        // as any save there is. A file written by hand or by an app counts as the editor would write
        // it: quotes, the order of the fields or a list's style alone aren't a change (F-0177).
        if (current is not null && (current.ETag == etag || publishing) && SameText(target, current.Text, text))
        {
            // Saved at the changes' version with the public text: they're undone (F-0320).
            if (publishing)
            {
                return await DropPendingAsync(target, pending!, cancellationToken)
                    ? new ContentSaved(target, current.ETag, ChangesDropped: true)
                    : new ContentConflict();
            }

            return new ContentSaved(target, current.ETag, Unchanged: true);
        }

        var saved = await store.WriteAsync(target, text, path is null ? null : publishing ? current!.ETag : etag, cancellationToken);
        if (saved is null)
        {
            return new ContentConflict();
        }

        if (publishing)
        {
            // Public now: if the delete fails, the copy is left holding what's public, and the next
            // open or save drops it (F-0321). The write stands, so the reload and the listeners follow.
            await DeleteQuietlyAsync(pending!);
        }

        // Written: the rest isn't stopped with the request, or no replica would reload (F-0114).
        await reloader.ReloadAfterWriteAsync(store);
        Tell(before, parsed.Item);
        return new ContentSaved(target, saved, Unscheduled: unscheduled);
    }

    /// <summary>
    /// Publishes an item's pending changes (ADR 0013): its pending copy becomes the public one, with
    /// the public copy's status, and is deleted. A changed slug leaves a redirect now.
    /// </summary>
    /// <param name="path">The item's path.</param>
    /// <param name="etag">The pending copy's ETag, as opened.</param>
    /// <param name="mayEdit">Whether the editor may change another item; null for every item (T-0177).</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>
    /// What happened: a conflict when the pending copy changed or is gone, or when the public copy
    /// changed since the changes were started (<see cref="ContentConflict.PublicChanged"/>).
    /// </returns>
    public async Task<SaveOutcome> PublishChangesAsync(string path, string etag, Func<ContentItem, bool>? mayEdit, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path))
        {
            return new ContentInvalid("That isn't a post's or page's file.");
        }

        // A copy already public (a publish half done, here or on another replica) is left for the
        // save, which drops it and answers Unchanged rather than a conflict (F-0321).
        if (await OpenEditableAsync(path, dropLeftOver: false, cancellationToken) is not { Pending: true } opened || opened.ETag != etag)
        {
            return new ContentConflict();
        }

        return await SaveAsync(path, opened.Draft, etag, 1, mayEdit, SaveMode.Publish, cancellationToken);
    }

    /// <summary>
    /// Makes the same change to an item and to its pending changes (ADR 0013), as replacing a
    /// medium does: the item is saved as it is (public at once when it's public), then its
    /// pending copy, changed alike, is based on the new public copy, so publishing the changes
    /// later isn't refused for this change. A pending copy already behind an earlier change to the
    /// public copy stays behind it.
    /// </summary>
    /// <param name="path">The item's path.</param>
    /// <param name="change">The change, to either copy's fields; what it returns unchanged isn't saved.</param>
    /// <param name="cancellationToken">Stops the saves.</param>
    /// <returns>
    /// The item's save; a conflict when the item changed meanwhile, to try again, or when its
    /// pending copy changed three times while this tried, with <see cref="ContentConflict.PublicSaved"/>
    /// when the item was saved already: not to try again (F-0322).
    /// </returns>
    public async Task<SaveOutcome> ChangeBothAsync(string path, Func<ContentDraft, ContentDraft> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (await OpenAsync(path, cancellationToken) is not { } opened || await store.ReadAsync(path, cancellationToken) is not { } before)
        {
            return new ContentInvalid("The item no longer exists.");
        }

        SaveOutcome outcome = new ContentSaved(path, opened.ETag, Unchanged: true);
        var changed = change(opened.Draft);
        var saved = false;
        if (changed != opened.Draft)
        {
            outcome = await SaveAsync(path, changed, opened.ETag, cancellationToken);
            if (outcome is not ContentSaved)
            {
                return outcome;
            }

            saved = true;
        }

        // The pending copy changed meanwhile: read again here, against the public copy as it was
        // before this change. Tried again from the start, the public copy would have the change
        // already, and a copy based on it before would look behind it (F-0322).
        for (var tries = 1; tries <= 3; tries++)
        {
            if (await store.ReadAsync(ContentPaths.PendingOf(path), cancellationToken) is not { } pending
                || ContentDraft.Read(path, pending.Text).Item is not { } item
                || await store.ReadAsync(path, cancellationToken) is not { } after)
            {
                return outcome;
            }

            var draft = ContentDraft.From(item);
            var pendingChanged = change(draft);
            var current = pending.BasedOn is null || pending.BasedOn == BaseOf(path, before.Text) || pending.BasedOn == BaseOf(path, after.Text);
            var basedOn = current ? BaseOf(path, after.Text) : pending.BasedOn;
            if (pendingChanged == draft && basedOn == pending.BasedOn)
            {
                return outcome;
            }

            var text = pendingChanged == draft ? pending.Text : pendingChanged.ToMarkdown();
            if (await store.WriteAsync(pending.Path, text, pending.ETag, basedOn, cancellationToken) is not null)
            {
                await reloader.ReloadAfterWriteAsync(store);
                return outcome;
            }
        }

        return new ContentConflict(PublicSaved: saved);
    }

    /// <summary>
    /// Schedules a published item's pending changes to go public at a time, or takes the time away
    /// so they wait for someone to publish them (T-0235). The scheduled publishing publishes them
    /// then, as <see cref="PublishChangesAsync"/> does.
    /// </summary>
    /// <param name="path">The item's path.</param>
    /// <param name="etag">The pending copy's ETag, as opened.</param>
    /// <param name="at">When they go public, later than now; null to take the time away.</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>The pending copy saved, with its new ETag; a conflict when it changed or is gone; invalid for a time not later than now, or an item that isn't published.</returns>
    public async Task<SaveOutcome> ScheduleChangesAsync(string path, string etag, DateTimeOffset? at, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path))
        {
            return new ContentInvalid("That isn't a post's or page's file.");
        }

        if (at is { } when && when <= time.GetUtcNow())
        {
            return new ContentInvalid("The time is past: publish the changes now instead, or choose a later time.", ContentField.PublishAt);
        }

        var item = await OpenAsync(path, cancellationToken);
        if (item is not { Draft.Status: ContentStatus.Published })
        {
            // Scheduled and due, it's public but not saved as published yet: the scheduled
            // publishing does that within half a minute (F-0327).
            return new ContentInvalid(item?.Draft is { Status: ContentStatus.Scheduled, PublishAt: { } due } && due <= time.GetUtcNow()
                ? DueNotPublished
                : "Only a published item's changes can be scheduled: an item that isn't public yet saves its changes in place.");
        }

        if (await store.ReadAsync(ContentPaths.PendingOf(path), cancellationToken) is not { } pending || pending.ETag != etag
            || ContentDraft.Read(path, pending.Text).Item is not { } changes)
        {
            return new ContentConflict();
        }

        var draft = ContentDraft.From(changes) with { Status = at is null ? ContentStatus.Published : ContentStatus.Scheduled, PublishAt = at?.ToUniversalTime() };
        var text = draft.ToMarkdown();
        if (string.Equals(text, pending.Text, StringComparison.Ordinal))
        {
            return new ContentSaved(path, pending.ETag, Unchanged: true, Pending: true);
        }

        var saved = await store.WriteAsync(pending.Path, text, pending.ETag, pending.BasedOn, cancellationToken);
        if (saved is null)
        {
            return new ContentConflict();
        }

        await reloader.ReloadAfterWriteAsync(store);
        return new ContentSaved(path, saved, Pending: true);
    }

    /// <summary>Discards an item's pending changes (ADR 0013): its pending copy is deleted, and the public copy stays.</summary>
    /// <param name="path">The item's path.</param>
    /// <param name="etag">The pending copy's ETag, as opened: newer changes aren't discarded.</param>
    /// <param name="cancellationToken">Stops the delete.</param>
    /// <returns>True when they were discarded; false when they changed or were gone.</returns>
    public async Task<bool> DiscardChangesAsync(string path, string etag, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path) || !await store.DeleteAsync(ContentPaths.PendingOf(path), etag, cancellationToken))
        {
            return false;
        }

        await reloader.ReloadAfterWriteAsync(store);
        return true;
    }

    // A public item's changes, into its pending copy (ADR 0013). Opened at the public copy's ETag,
    // the copy is started; opened at the copy's, it's updated. Changes undone, back to the public
    // text, drop the copy. Without keepSchedule, changed text takes a schedule off (Q-0014).
    private async Task<SaveOutcome> SavePendingAsync(string path, ContentDraft draft, string? etag, StoredFile current, StoredFile? pending, bool keepSchedule, CancellationToken cancellationToken)
    {
        if (etag != current.ETag && etag != pending?.ETag)
        {
            return new ContentConflict();
        }

        if (etag == current.ETag && pending is not null)
        {
            // Someone started changes since this was opened.
            return new ContentConflict();
        }

        var text = draft.ToMarkdown();
        if (SameContent(path, current.Text, text))
        {
            if (pending is null)
            {
                return new ContentSaved(path, current.ETag, Unchanged: true);
            }

            // Undone (F-0320): the public copy stays, and the changes are gone.
            return await DropPendingAsync(path, pending, cancellationToken)
                ? new ContentSaved(path, current.ETag, ChangesDropped: true)
                : new ContentConflict();
        }

        // Nothing new: the changes, and their time, stay as they are.
        if (pending is not null && SameContent(path, pending.Text, text))
        {
            return new ContentSaved(path, pending.ETag, Unchanged: true, Pending: true);
        }

        var unscheduled = !keepSchedule && draft.Status == ContentStatus.Scheduled;
        if (unscheduled)
        {
            text = (draft with { Status = ContentStatus.Published, PublishAt = null }).ToMarkdown();
        }

        var basedOn = pending?.BasedOn ?? BaseOf(path, current.Text);
        var saved = await store.WriteAsync(ContentPaths.PendingOf(path), text, pending?.ETag, basedOn, cancellationToken);
        if (saved is null)
        {
            return new ContentConflict();
        }

        await reloader.ReloadAfterWriteAsync(store);
        return new ContentSaved(path, saved, Pending: true, Unscheduled: unscheduled);
    }

    // Deletes a pending copy that holds nothing new, and reloads so the admin stops showing it:
    // false when it changed meanwhile.
    private async Task<bool> DropPendingAsync(string path, StoredFile pending, CancellationToken cancellationToken)
    {
        if (!await store.DeleteAsync(ContentPaths.PendingOf(path), pending.ETag, cancellationToken))
        {
            return false;
        }

        await reloader.ReloadAfterWriteAsync(store);
        return true;
    }

    // Deletes a pending copy after the write it follows, which stands: a failure is logged, not
    // thrown, so the reload and the listeners still follow (F-0321).
    private async Task DeleteQuietlyAsync(StoredFile pending)
    {
        try
        {
            await store.DeleteAsync(pending.Path, pending.ETag, CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogPendingNotDeleted(ex, pending.Path);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The pending copy {Path} couldn't be deleted after its item was written or deleted; the next open or save drops it")]
    private partial void LogPendingNotDeleted(Exception exception, string path);

    // Whether two texts say the same but for their status: a pending copy's status is its changes'
    // schedule, not the item's (T-0235).
    private static bool SameContent(string path, string a, string b) => BaseOf(path, a) == BaseOf(path, b);

    // Whether a stored text and a new one say the same, as the editor writes them.
    private static bool SameText(string path, string stored, string text) =>
        string.Equals(stored, text, StringComparison.Ordinal) || string.Equals(AsWritten(path, stored), text, StringComparison.Ordinal);

    /// <summary>
    /// What a pending copy is based on (ADR 0013), to keep with it as the store's <c>basedon</c>:
    /// the public copy as the editor writes it, without its status, which changes without changing
    /// what the copy was started from (a scheduled item that comes due is saved as published).
    /// </summary>
    /// <param name="path">The item's path.</param>
    /// <param name="text">The public copy's text.</param>
    /// <returns>A hash of it.</returns>
    public static string BaseOf(string path, string text)
    {
        var written = ContentDraft.Read(path, text).Item is { } item
            ? (ContentDraft.From(item) with { Status = ContentStatus.Published, PublishAt = null }).ToMarkdown()
            : text;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(written)))[..32];
    }

    /// <summary>
    /// Deletes an item for good (T-0110): its file goes, so it leaves the site and the editor,
    /// and its versions are no longer listed (storage keeps them for its retention period).
    /// </summary>
    /// <param name="path">Its path.</param>
    /// <param name="etag">The ETag it was opened at; a newer save isn't deleted.</param>
    /// <param name="cancellationToken">Stops the delete.</param>
    /// <returns>True when it was deleted; false when it changed or was gone.</returns>
    public async Task<bool> DeleteAsync(string path, string etag, CancellationToken cancellationToken)
    {
        if (!ContentPaths.IsValid(path))
        {
            return false;
        }

        var stored = await store.ReadAsync(path, cancellationToken);
        if (!await store.DeleteAsync(path, etag, cancellationToken))
        {
            return false;
        }

        // Its pending changes go with it (ADR 0013), read again if they change in between. One left
        // behind (the delete failed) is logged, and keeps a new item from taking the path (F-0312).
        for (var tries = 1; tries <= 3; tries++)
        {
            try
            {
                if (await store.ReadAsync(ContentPaths.PendingOf(path), CancellationToken.None) is not { } pending
                    || await store.DeleteAsync(pending.Path, pending.ETag, CancellationToken.None))
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogPendingNotDeleted(ex, ContentPaths.PendingOf(path));
                break;
            }
        }

        await reloader.ReloadAfterWriteAsync(store);
        Tell(stored is null ? null : ContentParser.Parse(path, stored.Text, content.Current.Site.Language).Item, null);
        return true;
    }

    /// <summary>Lists an item's earlier versions.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>Newest first.</returns>
    public Task<IReadOnlyList<Revision>> RevisionsAsync(string path, CancellationToken cancellationToken) =>
        ContentPaths.IsValid(path) ? store.ListRevisionsAsync(path, cancellationToken) : Task.FromResult<IReadOnlyList<Revision>>([]);

    /// <summary>
    /// Lists the versions of an item's pending changes (ADR 0013, T-0232): the saves since they were
    /// started, newest first. Empty when it has none, or the store keeps no versions.
    /// </summary>
    /// <param name="path">Its path.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>Newest first.</returns>
    public Task<IReadOnlyList<Revision>> PendingRevisionsAsync(string path, CancellationToken cancellationToken) =>
        ContentPaths.IsValid(path) ? store.ListRevisionsAsync(ContentPaths.PendingOf(path), cancellationToken) : Task.FromResult<IReadOnlyList<Revision>>([]);

    /// <summary>Opens an earlier version of an item, or of its pending changes, as a draft, to restore by saving it.</summary>
    /// <param name="path">The item's path.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="pending">Whether it's a version of the pending changes (<see cref="PendingRevisionsAsync"/>).</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>That version's fields, or null.</returns>
    public async Task<ContentDraft?> OpenRevisionAsync(string path, string versionId, bool pending, CancellationToken cancellationToken)
    {
        if (!pending)
        {
            return await OpenRevisionAsync(path, versionId, cancellationToken);
        }

        // Only the versions listed now: those of the current pending copy (T-0122). With the item's
        // status and time, as OpenForEditingAsync gives them: the copy's own say when the changes
        // go public, and saved as the item's, a schedule would take the item off the site (F-0310).
        return ContentPaths.IsValid(path)
            && (await PendingRevisionsAsync(path, cancellationToken)).Any(r => r.VersionId == versionId)
            && await store.ReadRevisionAsync(ContentPaths.PendingOf(path), versionId, cancellationToken) is { } text
            && ContentDraft.Read(path, text).Item is { } item
            && await OpenAsync(path, cancellationToken) is { } current
            ? ContentDraft.From(item) with { Status = current.Draft.Status, PublishAt = current.Draft.PublishAt }
            : null;
    }

    /// <summary>Opens an earlier version of an item as a draft, to restore by saving it.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>That version's fields, or null.</returns>
    /// <remarks>
    /// Only the versions listed for the item now: those of the file's current life. A file deleted
    /// and created again keeps its earlier life's versions in storage for a while, and whoever
    /// creates it again mustn't read them by their IDs (T-0122).
    /// </remarks>
    public async Task<ContentDraft?> OpenRevisionAsync(string path, string versionId, CancellationToken cancellationToken) =>
        ContentPaths.IsValid(path)
            && (await store.ListRevisionsAsync(path, cancellationToken)).Any(r => r.VersionId == versionId)
            && await store.ReadRevisionAsync(path, versionId, cancellationToken) is { } text
            && ContentDraft.Read(path, text).Item is { } item
            ? ContentDraft.From(item)
            : null;

    private void Tell(ContentItem? before, ContentItem? after)
    {
        foreach (var listener in changes)
        {
            listener.Changed(before, after);
        }
    }

    // A stored file as the editor writes it, or null when it doesn't parse.
    private static string? AsWritten(string path, string text) =>
        ContentDraft.Read(path, text).Item is { } item ? ContentDraft.From(item).ToMarkdown() : null;

    // posts/{slug}.md, or with -2, -3... when an earlier item already has that file.
    // A free file name for a new item; null when a file this replica hasn't loaded yet (saved a
    // moment ago on another one) already has the slug, which the catalog's check can't see (F-0119).
    private async Task<string?> NewPathAsync(ContentDraft draft, ContentCatalog catalog, CancellationToken cancellationToken)
    {
        var folder = draft.Kind == ContentKind.Page ? "pages" : "posts";
        var known = catalog.Posts.Concat(catalog.Pages).Concat(catalog.SpecialPages).Concat(catalog.Unpublished).Select(i => i.SourcePath).ToHashSet(StringComparer.Ordinal);

        // A special page has no slug: its file is named after its title (T-0159).
        var name = draft.Slug.Length > 0 ? draft.Slug : Slugs.FromTitle(draft.Title, "page");
        for (var n = 1; ; n++)
        {
            var candidate = n == 1 ? $"{folder}/{name}.md" : $"{folder}/{name}-{n}.md";
            if (await store.ReadAsync(candidate, cancellationToken) is not { } existing)
            {
                // Pending changes left at the path by a delete whose second delete failed aren't
                // this item's, and it mustn't take them up: the path is taken. Nothing is deleted
                // on a create's say-so (F-0312).
                if (await store.ReadAsync(ContentPaths.PendingOf(candidate), cancellationToken) is null)
                {
                    return candidate;
                }

                continue;
            }

            if (draft.Slug.Length > 0 && !known.Contains(candidate) && ContentParser.Parse(candidate, existing.Text, catalog.Site.Language).Item?.Slug == draft.Slug)
            {
                return null;
            }
        }
    }
}
