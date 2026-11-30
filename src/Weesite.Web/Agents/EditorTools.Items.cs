using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Weesite.Content;
using Weesite.Content.Media;
using Weesite.Web.Admin;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>A post or page as the editor tools list it.</summary>
/// <param name="Path">Its file, the ID the other tools take, such as <c>posts/hello-world.md</c>.</param>
/// <param name="Kind"><c>post</c> or <c>page</c>.</param>
/// <param name="Title">The title.</param>
/// <param name="Slug">The slug.</param>
/// <param name="Status"><c>draft</c>, <c>scheduled</c>, <c>published</c> or <c>archived</c>.</param>
/// <param name="Date">The publication date (posts), <c>yyyy-MM-dd</c>.</param>
/// <param name="PublishAt">When a scheduled item goes public, in UTC.</param>
/// <param name="Tags">The tags.</param>
/// <param name="Summary">The summary, if any.</param>
/// <param name="PendingChanges">True when the item is public and has changes that wait to be published (ADR 0013).</param>
internal sealed record EditorItem(
    string Path,
    string Kind,
    string Title,
    string Slug,
    string Status,
    string? Date,
    string? PublishAt,
    IReadOnlyList<string> Tags,
    string? Summary,
    bool PendingChanges);

/// <summary>A post or page in full, as stored.</summary>
/// <param name="Path">Its file.</param>
/// <param name="Version">The stored version: give it back when saving, so a save never overwrites someone else's.</param>
/// <param name="Markdown">The file: YAML front matter, then the Markdown text.</param>
/// <param name="PendingChanges">
/// True when the item is public and this is its pending changes (ADR 0013), not what visitors see:
/// <paramref name="Version"/> is the changes'.
/// </param>
/// <param name="Note">What pending changes mean, when there are some.</param>
internal sealed record EditorDocument(string Path, string Version, string Markdown, bool PendingChanges = false, string? Note = null);

/// <summary>A page of list_items (F-0163).</summary>
/// <param name="Items">The items on this page.</param>
/// <param name="Total">How many items match, on all pages.</param>
/// <param name="NextOffset">The offset of the next page, or null on the last one.</param>
internal sealed record EditorItemPage(IReadOnlyList<EditorItem> Items, int Total, int? NextOffset);

/// <summary>A post or page after <c>edit_item</c> (T-0197).</summary>
/// <param name="Path">Its file.</param>
/// <param name="Version">The new version, for the next save.</param>
/// <param name="Status">Its status now.</param>
/// <param name="Url">Its public address, once it's public and has one.</param>
/// <param name="PreviewUrl">Its unlisted preview for editors, while it isn't public or has no address.</param>
/// <param name="Unchanged">True when the edits left the file as it was: nothing was written and no version was made.</param>
/// <param name="Rebased">True when someone saved the item since the version given, and the edits were applied to theirs.</param>
/// <param name="Diff">The lines that changed, with three around each; null when none did, or the file is too long to compare.</param>
/// <param name="Note">Why a published item has no address, if it has none, and what pending changes mean.</param>
/// <param name="PendingChanges">True when the item is public and the edits wait in its pending changes (ADR 0013).</param>
internal sealed record EditorEdited(string Path, string Version, string Status, string? Url, string? PreviewUrl, bool Unchanged, bool Rebased, string? Diff, string? Note = null, bool PendingChanges = false);

/// <summary>An item's tags after <c>set_tags</c> (T-0186).</summary>
/// <param name="Path">Its file.</param>
/// <param name="Version">The new version, for the next save.</param>
/// <param name="Tags">Its tags now, in order.</param>
/// <param name="NewTags">Those of them no other post or page carries: check they aren't misspellings of a tag in use.</param>
/// <param name="Unchanged">True when it already had these tags: nothing was written.</param>
/// <param name="PendingChanges">True when the item is public and the tags wait in its pending changes (ADR 0013).</param>
/// <param name="Note">What pending changes mean, and when this save took their time off (Q-0014).</param>
internal sealed record EditorTagsSaved(string Path, string Version, IReadOnlyList<string> Tags, IReadOnlyList<string> NewTags, bool Unchanged, bool PendingChanges = false, string? Note = null);

/// <summary>A tag of the site's posts (T-0140).</summary>
/// <param name="Name">The tag, exactly as posts carry it.</param>
/// <param name="Posts">How many published posts carry it.</param>
/// <param name="NotPublic">How many of the editor's drafts, scheduled and archived posts carry it.</param>
/// <param name="Colour">Its colour from the tags page, if it has one.</param>
/// <param name="Description">What it's about, from the tags page, if it has one.</param>
internal sealed record EditorTag(string Name, int Posts, int NotPublic, string? Colour, string? Description);

/// <summary>A post or page rendered as the site would show it (F-0123).</summary>
/// <param name="Title">Its title.</param>
/// <param name="Html">The text as HTML, as on the site: sanitized, headings shifted, code highlighted.</param>
/// <param name="Words">The number of words.</param>
/// <param name="ReadingMinutes">The reading time the site shows.</param>
/// <param name="Problems">What the site would skip or warn about: images without alt text, unknown media, unsafe links.</param>
/// <param name="PreviewUrl">The stored item's preview page, for the editor to look at in a browser (for pending changes, their preview); null for unsaved text.</param>
internal sealed record EditorPreview(string Title, string Html, int Words, int ReadingMinutes, IReadOnlyList<string> Problems, string? PreviewUrl);

// The item tools: list, read, preview, create, change, tag and publish posts and pages.
internal sealed partial class EditorTools
{
    /// <summary>Lists the posts and pages the editor may change.</summary>
    /// <param name="kind"><c>post</c>, <c>page</c>, or empty for both.</param>
    /// <param name="status">Only this status, or empty for all but archived ones.</param>
    /// <param name="query">Only items whose title, slug or tags contain this.</param>
    /// <param name="limit">The most items to return.</param>
    /// <param name="offset">How many matching items to skip, for the next page.</param>
    /// <returns>A page of the items, newest posts first, then pages by title.</returns>
    [McpServerTool(Name = "list_items", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List the site's posts and pages you may edit, drafts and scheduled ones included: path (the ID other tools take), title, slug, status, dates, tags, summary, and pendingChanges: true when a public item has changes that wait to be published. Authors see only their own posts. Archived items appear only when asked for with status=archived. Returns a page: total says how many match, and nextOffset, when there are more, is the offset to ask for next.")]
    public EditorItemPage ListItems(
        [Description("post, page, or empty for both.")] string? kind = null,
        [Description("draft, scheduled, published or archived; empty for everything but archived.")] string? status = null,
        [Description("Only items whose title, slug or tags contain this text.")] string? query = null,
        [Description("The most items to return, 1 to 200.")] int limit = 50,
        [Description("How many matching items to skip: the nextOffset of the previous page.")] int offset = 0)
    {
        // Checked first, so a wrong value says so rather than finding nothing (F-0115).
        kind = kind?.Trim().ToUpperInvariant() switch
        {
            null or "" => null,
            "POST" or "POSTS" => "post",
            "PAGE" or "PAGES" => "page",
            _ => throw new McpException("kind is post, page or empty."),
        };
        status = status?.Trim().ToUpperInvariant() switch
        {
            null or "" => null,
            "DRAFT" => "draft",
            "SCHEDULED" => "scheduled",
            "PUBLISHED" => "published",
            "ARCHIVED" => "archived",
            _ => throw new McpException("status is draft, scheduled, published, archived or empty."),
        };
        var user = User();
        var catalog = content.Current;
        var now = time.GetUtcNow();
        var items = catalog.AllItems
            .Where(i => EditorRights.CanEdit(user, i.Kind, i.AuthorId, isNew: false))
            .Where(i => kind is null || i.Kind == (kind == "post" ? ContentKind.Post : ContentKind.Page))
            .Where(i => status is null ? StatusOf(i) != "archived" : StatusOf(i) == status);
        if (query?.Trim().TrimStart('#') is { Length: > 0 } text)
        {
            items = items.Where(i => i.Title.Contains(text, StringComparison.CurrentCultureIgnoreCase)
                || i.Slug.Contains(text, StringComparison.OrdinalIgnoreCase)
                || i.Tags.Any(t => t.Contains(text, StringComparison.OrdinalIgnoreCase)));
        }

        var matching = items.ToList();
        var (skip, take) = Page(offset, limit);
        List<EditorItem> page = [.. matching
            .OrderBy(i => i.Kind == ContentKind.Page)
            .ThenByDescending(i => i.Date)
            .ThenBy(i => i.Title, StringComparer.CurrentCulture)
            .Skip(skip)
            .Take(take)
            .Select(i => new EditorItem(
                i.SourcePath,
                i.Kind == ContentKind.Page ? "page" : "post",
                i.Title,
                i.Slug,
                StatusOf(i),
                i.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                i.Status == ContentStatus.Scheduled ? i.PublishAt?.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture) : null,
                i.Tags,
                i.Summary,
                catalog.PendingOf(i.SourcePath) is not null && i.IsPublicAt(now)))];
        return new EditorItemPage(page, matching.Count, NextOffset(skip, page.Count, matching.Count));
    }

    /// <summary>Gets a post or page as stored.</summary>
    /// <param name="path">Its path, from list_items.</param>
    /// <param name="published">Whether to get the published version rather than the changes that wait (T-0233).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The file and its version.</returns>
    [McpServerTool(Name = "get_item", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Get a post or page as stored: its front matter (title, slug, status, dates, tags, summary, image) and Markdown text, with the version to give back when saving it. Takes the path from list_items. For a public item with changes that wait to be published, it gives those changes (pendingChanges: true) and their version; visitors still see the public version, which published: true gives, to read or compare.")]
    public async Task<EditorDocument> GetItemAsync(
        [Description("The item's path from list_items, such as posts/hello-world.md.")] string path,
        [Description("True for the published version of an item whose changes wait, as visitors see it; only to read it: save the changes at the version get_item gives without it.")] bool published = false,
        CancellationToken cancellationToken = default)
    {
        // The published version, to read beside the changes (T-0233): its version isn't one to
        // save at while they wait, as a save goes into them.
        if (published)
        {
            var stored = await OpenAsync(path, cancellationToken);
            var waiting = content.Current.PendingOf(stored.Path) is not null;
            return new EditorDocument(stored.Path, stored.ETag, stored.Draft.ToMarkdown(), waiting, waiting ? PublishedNote : null);
        }

        // What the editor opens: a public item's pending changes, when it has some (ADR 0013).
        var opened = await OpenForEditingAsync(path, cancellationToken);
        var note = opened.ChangesAt is { } at
            ? $"{PendingNote} They're scheduled to go public at {at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)} (schedule_changes)."
            : opened.Pending ? PendingNote : null;
        return new EditorDocument(opened.Path, opened.ETag, opened.Draft.ToMarkdown(), opened.Pending, note);
    }

    /// <summary>Renders a post or page as the site would show it.</summary>
    /// <param name="path">A stored item's path, to preview it as saved.</param>
    /// <param name="markdown">Or a whole file, to preview text before saving it.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The rendered item.</returns>
    [McpServerTool(Name = "preview_item", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Preview a post or page as the site would show it, before publishing: the HTML the site renders (sanitized, headings shifted under the title, code highlighted), its word count and reading time, and the problems the site would warn about, each with its line in the file (images without alt text, media that isn't in Media, images from other sites, braces after an image that aren't a placement, links whose scheme isn't allowed, relative links, the front matter image, a summary over 160 characters). Give a stored item's path (for a public item with pending changes, those changes, as get_item gives them), or a whole file to check text before saving it. For a stored item it also gives its preview page, for a person to look at in a browser signed in to /admin; to look at the page yourself, use create_preview_link.")]
    public async Task<EditorPreview> PreviewItemAsync(
        [Description("A stored item's path, such as posts/hello-world.md; or leave it out and give markdown.")] string? path = null,
        [Description("A whole file (--- front matter --- then the text) to preview without saving it.")] string? markdown = null,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        ContentDraft draft;
        string? previewUrl = null;
        if (!string.IsNullOrWhiteSpace(markdown))
        {
            draft = Parse(path ?? "preview.md", markdown);
        }
        else if (!string.IsNullOrWhiteSpace(path))
        {
            var opened = await OpenForEditingAsync(path, cancellationToken);
            draft = opened.Draft;
            var catalog = content.Current;
            var request = http.HttpContext!.Request;
            // A special page Site settings don't place has no address: its preview page, not "/" (F-0233).
            // Pending changes: the admin's preview of them, not the public address (ADR 0013).
            previewUrl = opened.Pending
                ? catalog.PublishedItems.FirstOrDefault(i => i.SourcePath == path) is { } live ? urls.Absolute(request, PreviewUrls.ChangesOf(live)) : null
                : catalog.PublishedItems.FirstOrDefault(i => i.SourcePath == path) is { } item
                    ? urls.Absolute(request, ContentUrls.PathOf(item) is { Length: > 0 } address ? address : PreviewUrls.Of(item))
                    : catalog.Unpublished.FirstOrDefault(i => i.SourcePath == path) is { Status: not ContentStatus.Archived } waiting
                        ? urls.Absolute(request, PreviewUrls.Of(waiting))
                        : null;
        }
        else
        {
            throw new McpException("Give a stored item's path, or the markdown to preview.");
        }

        if (!EditorRights.CanEdit(user, draft.Kind, draft.AuthorId, isNew: path is null))
        {
            throw new McpException("You may not preview that item.");
        }

        // One render at a time per editor (T-0177), shared with the admin's preview and exports.
        using var turn = await gate.EnterAsync(user, RenderGate.RequestWait, cancellationToken) ?? throw new McpException("Another preview of yours is still being made: try again in a moment.");

        // Lines as in the whole file, the front matter included (F-0146).
        var media = content.Current.Media;
        var rendered = renderer.Render(draft.Body, media, ContentParser.BodyLine(string.IsNullOrWhiteSpace(markdown) ? draft.ToMarkdown() : markdown));
        var words = rendered.Words;
        var problems = rendered.Problems.ToList();
        if (draft.Image?.Trim() is { Length: > 0 } image)
        {
            if (!image.StartsWith(MediaAddress.Prefix, StringComparison.Ordinal))
            {
                problems.Add($"The front matter image {image} isn't a /media/ address: link previews show the site's generated card instead.");
            }
            else if (!ReferenceEquals(media, MediaIndex.Empty) && !(MediaAddress.NameOfLink(image) is { } imageName && media.Has(imageName)))
            {
                problems.Add($"The front matter image {image} isn't in Media.");
            }

            if (string.IsNullOrWhiteSpace(draft.ImageAlt))
            {
                problems.Add("The front matter image has no image_alt: link previews describe it with the title.");
            }
        }

        if (draft.Summary?.Length > ContentDraft.MaxSummaryLength)
        {
            problems.Add($"The summary has {draft.Summary.Length} characters; at most {ContentDraft.MaxSummaryLength} are saved.");
        }

        // As the public page writes it: the SEO title or the title, then the site's name.
        var titleTag = $"{(string.IsNullOrWhiteSpace(draft.SeoTitle) ? draft.Title : draft.SeoTitle).Trim()} · {content.Current.Site.Name}";
        if (titleTag.Length > ContentDraft.TitleTagLength)
        {
            problems.Add($"The page's <title>, \"{titleTag}\", has {titleTag.Length} characters; search engines show about {ContentDraft.TitleTagLength}. Give it a shorter seo_title (the heading keeps the title).");
        }

        return new EditorPreview(draft.Title, rendered.Html, words, ContentItem.MinutesFor(words), problems, previewUrl);
    }

    /// <summary>Describes the Markdown a post or page may use (F-0136).</summary>
    /// <returns>The guide, as Markdown.</returns>
    [McpServerTool(Name = "markdown_guide", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The Markdown posts and pages may use on this site: headings and their links, lists, tables, footnotes and the other extensions, text styles, links, images and files from Media with alt text and captions, and code blocks with the languages the site highlights and an optional file name. Read it before writing a post.")]
    public string MarkdownGuideTool() => MarkdownGuide.Text(content.Current.Site.Name, highlighter.Languages);

    /// <summary>
    /// Lists the tags posts carry, so an app reuses them instead of inventing near-duplicates
    /// (T-0140): those of published posts, of the unpublished posts the editor may change (an author
    /// doesn't learn another's draft topics), and those set up on the tags page.
    /// </summary>
    /// <returns>The tags, most used first, then by name.</returns>
    [McpServerTool(Name = "list_tags", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List the tags the site's posts use, most used first: each tag's name, how many published posts carry it (posts), how many of your drafts, scheduled and archived posts do (notPublic), and its colour and description from the tags page. Tags are matched exactly, case included. When tagging a post, reuse these names; add a new tag only when none of them fits.")]
    public IReadOnlyList<EditorTag> ListTags()
    {
        var user = User();
        var catalog = content.Current;
        var notPublic = catalog.Unpublished
            .Where(i => i.Kind == ContentKind.Post && EditorRights.CanEdit(user, i.Kind, i.AuthorId, isNew: false))
            .SelectMany(i => i.Tags)
            .CountBy(t => t, StringComparer.Ordinal)
            .ToDictionary(StringComparer.Ordinal);
        return [.. catalog.Tags.Keys.Concat(notPublic.Keys).Concat(catalog.Site.Tags.Keys)
            .Distinct(StringComparer.Ordinal)
            .Select(t => new EditorTag(t, catalog.Tags.GetValueOrDefault(t)?.Count ?? 0, notPublic.GetValueOrDefault(t), catalog.Site.ColourOf(t), catalog.Site.DescriptionOf(t)))
            .OrderByDescending(t => t.Posts + t.NotPublic)
            .ThenBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>Creates a post or page, always as a draft.</summary>
    /// <param name="markdown">The file: front matter and text.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>Where it was saved.</returns>
    [McpServerTool(Name = "create_item", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Create a post or page as a draft, from a Markdown file with YAML front matter like get_item returns: title, seo_title (optional: a shorter title for the browser tab and search results, which the site's name follows; the heading keeps the title), slug (a page may leave it out: a special page, which Site settings show as the privacy policy, the terms or the contact form's text), kind (post or page; authors only post), date (yyyy-MM-dd, posts), tags, summary (at most 160 characters: search engines show about that many), lang (a code such as hu, only when the item isn't in the site's language), image and image_alt (the picture link previews show, a /media/ address, and what it shows), then the text (at most 100,000 characters). Images need alt text: ![what it shows](/media/...). markdown_guide lists the Markdown the site supports. It stays a draft whatever the front matter says; use set_status to publish or schedule it.")]
    public async Task<EditorSaved> CreateItemAsync(
        [Description("The whole file: --- front matter --- then the Markdown text.")] string markdown,
        CancellationToken cancellationToken)
    {
        var user = User();
        var draft = Parse("new.md", markdown);
        if (!EditorRights.CanEdit(user, draft.Kind, null, isNew: true))
        {
            throw new McpException("Authors can create posts only.");
        }

        // Admins may name another author; an author's posts are their own.
        var authorId = user.IsInRole(nameof(EditorRole.Admin)) ? draft.AuthorId ?? EditorRights.AuthorId(user) : EditorRights.AuthorId(user);
        draft = draft with { Status = ContentStatus.Draft, PublishAt = null, AuthorId = authorId, RedirectFrom = [] };
        return await SaveAsync(null, draft, null, AuditActions.ByApp + AuditActions.ItemCreated, cancellationToken, ContentParser.BodyLine(markdown));
    }

    /// <summary>Saves new text and front matter for a post or page.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The version get_item gave.</param>
    /// <param name="markdown">The whole new file.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The new version.</returns>
    [McpServerTool(Name = "update_item", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Replace a post's or page's front matter and text with a whole new file, saved only if nobody saved it since the version you read (get_item). Its kind, author and status stay as they are: use set_status to publish, schedule, unpublish or archive. On a public item (published, or scheduled and due) the changes wait (pendingChanges: true): visitors see the public version until publish_changes publishes them, and a changed slug keeps the old address as a redirect from then. If an editor scheduled the changes and this app may not publish, or must ask first, the save takes the time off (the note says so). An app allowed drafts only can change drafts only; one allowed edits can change any item, keeping its status. For small changes, use edit_item: it replaces exact text without sending the whole file.")]
    public async Task<EditorSaved> UpdateItemAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version from get_item (or from your last save).")] string version,
        [Description("The whole new file: --- front matter --- then the Markdown text.")] string markdown,
        CancellationToken cancellationToken)
    {
        var stored = await OpenEditableAsync(path, cancellationToken);
        var draft = KeepIdentity(Parse(path, markdown), stored.Draft);
        return await SaveAsync(path, draft, version, AuditActions.ByApp + AuditActions.ItemSaved, cancellationToken, ContentParser.BodyLine(markdown));
    }

    /// <summary>Replaces exact text in a post or page, without the whole file passing through the app (T-0197).</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The version get_item gave.</param>
    /// <param name="edits">The replacements, in order.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The new version, whether the edits were rebased, and the lines that changed.</returns>
    [McpServerTool(Name = "edit_item", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change part of a post or page without sending the whole file: each edit replaces an old_text with a new_text in the file as get_item returns it (front matter included), in order, each in the text the edits before it left. Every old_text must appear exactly once, spaces and line breaks included: give enough of the text around it. If one doesn't apply, nothing is saved and the error says which edit and why. 1 to 50 edits. Saved at the version you read; if someone saved the item since, the edits are applied to their version when every old_text still matches once (rebased: true), and refused otherwise. Its kind, author and status stay as they are, as with update_item: use set_status to change the status. On a public item the edits wait in its pending changes until publish_changes publishes them (pendingChanges: true). If an editor scheduled the changes and this app may not publish, or must ask first, the save takes the time off (the note says so). Returns the new version and the lines that changed (diff). An app allowed drafts only can change drafts only; one allowed edits can change any item, keeping its status.")]
    public async Task<EditorEdited> EditItemAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version from get_item (or from your last save).")] string version,
        [Description("The replacements, applied in order, such as [{\"old_text\": \"at dusk.\", \"new_text\": \"at dawn.\"}].")] ItemEdit?[] edits,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new McpException("Give the version from get_item (or from your last save).");
        }

        // At the version read; if someone saves in between, apply the edits to theirs, as set_tags
        // does, but only when every old text still matches once.
        return await RebasingAsync(async () =>
        {
            var stored = await OpenEditableAsync(path, cancellationToken);
            var before = stored.Draft.ToMarkdown();
            var rebased = !string.Equals(stored.ETag, version, StringComparison.Ordinal);
            var markdown = ItemEdits.Apply(before, edits) switch
            {
                ItemEditResult.Applied applied => applied.File,
                ItemEditResult.Refused refused => throw new McpException(rebased
                    ? $"Someone saved this item since the version you have, and the edits don't apply to the new version. {refused.Reason} get_item again, then make your edits to the new version."
                    : refused.Reason),
            };

            var draft = KeepIdentity(Parse(path, markdown), stored.Draft);
            if (await TrySaveAsync(path, draft, stored.ETag, AuditActions.ByApp + AuditActions.ItemEdited, cancellationToken, ContentParser.BodyLine(markdown)) is not { } saved)
            {
                return null;
            }

            var lines = saved.Unchanged ? null : LineDiff.Compare(before, draft.ToMarkdown());
            var diff = lines is null || lines.All(l => l.Kind == DiffKind.Same) ? null : LineDiff.Text(LineDiff.Around(lines, 3));
            return new EditorEdited(saved.Path, saved.Version, saved.Status, saved.Url, saved.PreviewUrl, saved.Unchanged, rebased, diff, saved.Note, saved.PendingChanges);
        });
    }

    /// <summary>Publishes, schedules, unpublishes or archives a post or page.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The version last read or saved.</param>
    /// <param name="status">The new status.</param>
    /// <param name="publishAt">When a scheduled item goes public.</param>
    /// <param name="server">The request's server: what the client supports, to ask the editor (T-0198).</param>
    /// <param name="request">The tool call: the editor's answer, on a retry.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <returns>The new version and status.</returns>
    [McpServerTool(Name = "set_status", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Change a post's or page's status: published (public now, in feeds and search), scheduled (public at publishAt), draft (seen only in /admin and its previews) or archived (off the site, kept in /admin). Saved only if nobody saved it since the version you give. Only for apps allowed to publish; others get an error that says so. If the editor asked to be asked first, publishing and scheduling wait for their answer in the app; when they decline, nothing changes. A public item's pending changes: unpublishing, scheduling for later or archiving takes them as the item's text, at their version from get_item; publishing an item that's already public leaves them pending: publish them with publish_changes.")]
    public async Task<EditorSaved> SetStatusAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version from get_item or your last save.")] string version,
        [Description("published, scheduled, draft or archived.")] string status,
        McpServer server,
        RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request,
        [Description("For scheduled: when it goes public, with an offset, such as 2026-12-01T09:00:00Z.")] string? publishAt = null,
        CancellationToken cancellationToken = default)
    {
        if (!Has(User(), Agents.OAuth.EditorBearerHandler.PublishClaim))
        {
            throw new McpException(Has(User(), Agents.OAuth.EditorBearerHandler.EditClaim) ? EditsOnly : DraftsOnly);
        }

        // At a public item's pending changes, when it has some: a status change that takes it off
        // the site takes them as its text (ADR 0013). At the public version they'd be left behind.
        var stored = await OpenForEditingAsync(path, cancellationToken);
        if (stored.Pending && !string.Equals(stored.ETag, version, StringComparison.Ordinal))
        {
            throw new McpException(Conflict);
        }

        var (newStatus, at) = status switch
        {
            "published" => (ContentStatus.Published, (DateTimeOffset?)null),
            "draft" => (ContentStatus.Draft, null),
            "archived" => (ContentStatus.Archived, null),
            "scheduled" => (ContentStatus.Scheduled, ScheduleTime(publishAt)),
            _ => throw new McpException("status is published, scheduled, draft or archived."),
        };
        var draft = stored.Draft with { Status = newStatus, PublishAt = at };

        // The editor asked to be asked in the app before anything goes public (T-0198): at the
        // stored version only, so the question is about what would be published.
        if (newStatus is ContentStatus.Published or ContentStatus.Scheduled
            && (stored.Draft.Status != newStatus || stored.Draft.PublishAt != at)
            && Has(User(), Agents.OAuth.EditorBearerHandler.AskBeforePublishingClaim))
        {
            if (!string.Equals(stored.ETag, version, StringComparison.Ordinal))
            {
                throw new McpException(Conflict);
            }

            await confirmations.ConfirmAsync(server, request, User(), stored.Path, version, stored.Draft.Title, status, at);
        }

        return await SaveAsync(path, draft, version, AuditActions.ByApp + AuditActions.StatusPrefix + status, cancellationToken);
    }

    private DateTimeOffset ScheduleTime(string? publishAt) =>
        ContentParser.TryParsePublishAt(publishAt, out var at)
            ? at > time.GetUtcNow() ? at : throw new McpException("publishAt is in the past: use status published to publish now.")
            : throw new McpException("A scheduled item needs a publish time (publishAt), a time with an offset, such as 2026-12-01T09:00:00Z.");

    /// <summary>Adds tags to a post or page and removes others, leaving the rest of it as it is (T-0186).</summary>
    /// <param name="path">Its path.</param>
    /// <param name="add">Tags to add.</param>
    /// <param name="remove">Tags to remove.</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>The tags now and the new version.</returns>
    [McpServerTool(Name = "set_tags", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Add tags to a post or page and remove others, without sending the file again: the title, text and every other field stay as they are. Applied to the current version, so it needs no get_item and no version, and keeps a tag someone else added meanwhile. Tags are lowercase slugs (a leading # is dropped); reuse the ones list_tags gives, and an item has at most 20. Removing a tag the item doesn't have changes nothing. Returns the item's tags now, and newTags: those no other item carries, to check for typos. On a public item the tags wait in its pending changes until publish_changes publishes them (pendingChanges: true). If an editor scheduled the changes and this app may not publish, or must ask first, the save takes the time off (the note says so). An app allowed drafts only can change drafts only.")]
    public async Task<EditorTagsSaved> SetTagsAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("Tags to add, such as [\"travel\", \"photography\"].")] string[]? add = null,
        [Description("Tags to remove.")] string[]? remove = null,
        CancellationToken cancellationToken = default)
    {
        var adding = TagList(add);
        var removing = TagList(remove);
        if (adding.Count == 0 && removing.Count == 0)
        {
            throw new McpException("Give tags to add or to remove.");
        }

        if (adding.Intersect(removing, StringComparer.Ordinal).FirstOrDefault() is { } both)
        {
            throw new McpException($"The tag {both} is both added and removed: give it once.");
        }

        if (adding.FirstOrDefault(t => !Slugs.IsValid(t)) is { } bad)
        {
            throw new McpException($"The tag {bad} isn't a slug: use lowercase letters, digits and single hyphens, such as street-photography.");
        }

        // At the version just read; if someone saves in between, read again and apply the change to theirs.
        return await RebasingAsync(async () =>
        {
            var stored = await OpenEditableAsync(path, cancellationToken);
            List<string> tags = [.. stored.Draft.Tags.Where(t => !removing.Contains(t)), .. adding.Where(t => !stored.Draft.Tags.Contains(t))];
            if (await TrySaveAsync(path, stored.Draft with { Tags = tags }, stored.ETag, AuditActions.ByApp + AuditActions.TagsSaved, cancellationToken) is not { } saved)
            {
                return null;
            }

            var inUse = content.Current.AllItems.Where(i => i.SourcePath != saved.Path).SelectMany(i => i.Tags).ToHashSet(StringComparer.Ordinal);
            return new EditorTagsSaved(saved.Path, saved.Version, tags, [.. tags.Where(t => !inUse.Contains(t))], saved.Unchanged, saved.PendingChanges, saved.Note);
        });
    }

    // Tags as given: trimmed, without a leading #, in lowercase as the editor writes them, once each.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Globalization", "CA1308", Justification = "Tags are lowercase slugs by definition.")]
    private static List<string> TagList(string[]? tags) =>
        [.. (tags ?? []).Select(t => (t ?? "").Trim().TrimStart('#').ToLowerInvariant()).Where(t => t.Length > 0).Distinct(StringComparer.Ordinal)];
}
