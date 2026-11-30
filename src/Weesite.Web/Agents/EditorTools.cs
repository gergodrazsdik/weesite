using System.Collections.Frozen;
using System.Security.Claims;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Weesite.Content;
using Weesite.Content.Media;
using Weesite.Web.Admin;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>A saved post or page.</summary>
/// <param name="Path">Its file.</param>
/// <param name="Version">The new version, for the next save.</param>
/// <param name="Status">Its status now.</param>
/// <param name="Url">Its public address, once it's public and has one.</param>
/// <param name="PreviewUrl">Its unlisted preview for editors, while it isn't public or has no address.</param>
/// <param name="Unchanged">True when the item already had this text: nothing was written and no version was made (F-0174).</param>
/// <param name="Note">Why a published item has no address, if it has none (F-0233), and what pending changes mean.</param>
/// <param name="PendingChanges">
/// True when the item is public and the changes wait in its pending copy (ADR 0013): visitors see the
/// public version until they're published or discarded, and <paramref name="Version"/> is the changes'.
/// </param>
internal sealed record EditorSaved(string Path, string Version, string Status, string? Url, string? PreviewUrl, bool Unchanged = false, string? Note = null, bool PendingChanges = false);

/// <summary>
/// The editor MCP tools (ADR 0007), served at <c>/mcp/editor</c> to apps an editor allowed: the
/// editor's own view of the content, drafts included, with the admin's rights (authors see and
/// change only their own posts).
/// </summary>
[McpServerToolType]
internal sealed partial class EditorTools(
    ContentCatalogProvider content,
    ContentEditor editor,
    MediaLibrary media,
    Weesite.Content.Markdown.MarkdownRenderer renderer,
    Weesite.Content.Markdown.CodeHighlighter highlighter,
    EditorMediaWrites writes,
    MediaUploads uploads,
    IAuditLog audit,
    SiteUrls urls,
    IHttpContextAccessor http,
    TimeProvider time,
    RenderGate gate,
    PreviewLinks links,
    PublishConfirmations confirmations)
{
    /// <summary>
    /// The names of the editor tools: <c>/mcp/editor</c> serves these and nothing else, <c>/mcp</c>
    /// never these. Found from the tool methods of this class and <see cref="CommentTools"/>, so a
    /// new tool can't be left off (T-0206).
    /// </summary>
    public static readonly IReadOnlySet<string> Names = new[] { typeof(EditorTools), typeof(CommentTools) }
        .SelectMany(type => type.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static))
        .Select(method => System.Reflection.CustomAttributeExtensions.GetCustomAttribute<McpServerToolAttribute>(method)?.Name)
        .OfType<string>()
        .ToFrozenSet(StringComparer.Ordinal);

    private const int MaxLimit = 200;

    // What the editor let the app do (the consent, F-0070): drafts only can't change what visitors
    // see; edits can change any item but not its status, and a public item's changes wait (ADR 0013).
    internal const string DraftsOnly =
        "This app may write drafts only: it can't change published, scheduled or archived items, or any item's status. Do that in /admin, or connect the app again and allow edits or publishing.";

    // A published special page that Site settings show nowhere (T-0159, F-0233).
    private const string NotPlaced =
        "This page has no slug, so it's a special page: it has no public address until Site settings in /admin use it as the home page, the privacy policy, the terms or the contact page. Until then, previewUrl shows it to editors.";

    private const string Conflict =
        "Someone saved this item since the version you have: get_item again, then make your change to the new version.";

    private const string EditsOnly =
        "This app may edit but not publish: it can't change any item's status or publish an item's pending changes. Publish, schedule, unpublish or archive in /admin, or connect the app again and allow publishing.";

    // A public item's changes, saved but not public (ADR 0013).
    internal const string PublishedNote =
        "This is the published version, as visitors see it; changes to it wait to be published. Save those at the version get_item gives without published: true, not at this one. get_version_diff with from: \"published\" shows what they change.";

    internal const string PendingNote =
        "The item is public, so these changes wait: visitors see the public version until the changes are published (publish_changes now or schedule_changes at a time, for an app allowed to publish, or in /admin) or discarded (discard_changes). get_item reads them; create_preview_link shows them.";

    // A save into changes scheduled to go public, by an app that may not publish them unasked (Q-0014).
    internal const string UnscheduledEdits =
        "They were scheduled to go public at a time; as this app may not publish, this save took the time off, so what it saved doesn't go public on a schedule set for other text. They wait for an editor to publish or schedule them in /admin.";

    internal const string UnscheduledAsk =
        "They were scheduled to go public at a time; as the editor asked to be asked before anything goes public, this save took the time off, so what it saved doesn't go public on a schedule they confirmed for other text. schedule_changes schedules them again, asking first.";

    // A save into a scheduled item that isn't public yet, by an app that may not publish it unasked (Q-0016).
    internal const string UnscheduledItemEdits =
        "The item was scheduled to go public at a time; as this app may not publish, this save took the time off and made it a draft again, so what it saved doesn't go public on a schedule set for other text. An editor schedules it again in /admin.";

    internal const string UnscheduledItemAsk =
        "The item was scheduled to go public at a time; as the editor asked to be asked before anything goes public, this save took the time off and made it a draft again, so what it saved doesn't go public on a schedule they confirmed for other text. set_status schedules it again, asking first.";

    // A save that put a public item's text back as it is public: its pending changes are gone (F-0320).
    internal const string ChangesDroppedNote =
        "What you saved is the public version's text, so the item's pending changes were discarded: visitors see what they saw, and there are no changes waiting.";

    // Publishing pending changes over a public copy that changed since they were started (ADR 0013).
    internal const string PublicChanged =
        "The public version of this item changed since its pending changes were started (someone published a change meanwhile), so publishing the changes would undo that, and nothing was changed. Leave it to the editor in /admin, or discard_changes, get_item for what's public now and make the changes again on it.";

    private static bool Has(ClaimsPrincipal user, string claim) => user.HasClaim(c => c.Type == claim);

    // A page of a list: the offset is never negative, and the limit is 1 to MaxLimit.
    private static (int Skip, int Take) Page(int offset, int limit) => (Math.Max(offset, 0), Math.Clamp(limit, 1, MaxLimit));

    // Where the next page starts, or null when this one reached the end.
    private static int? NextOffset(int skip, int count, int total) => skip + count < total ? skip + count : null;

    private static string Email(ClaimsPrincipal user) => EditorClaims.Email(user);


    // A file parsed as the public site does, so a save can't store what the site would skip; one
    // without lang keeps none, and follows the site's language (U-39).
    private static ContentDraft Parse(string path, string markdown)
    {
        var result = ContentDraft.Read(path, markdown ?? "");
        return result.Item is { } item
            ? ContentDraft.From(item)
            : throw new McpException(result.Error is { } error ? ContentParser.Reason(error) : "The file couldn't be read.");
    }

    // An item to change, as the app's consent allows: an app allowed drafts only changes drafts only.
    // A public item's pending changes when it has some, as the editor opens it (ADR 0013).
    private async Task<OpenedItem> OpenEditableAsync(string path, CancellationToken cancellationToken)
    {
        var stored = await OpenForEditingAsync(path, cancellationToken);
        return !Has(User(), Agents.OAuth.EditorBearerHandler.EditClaim) && stored.Draft.Status != ContentStatus.Draft
            ? throw new McpException(DraftsOnly)
            : stored;
    }

    // A file the app sent, with what it may not change taken from the stored item: its kind,
    // author, status, publish time and old addresses (set_status changes the status).
    private static ContentDraft KeepIdentity(ContentDraft sent, ContentDraft stored) => sent with
    {
        Kind = stored.Kind,
        AuthorId = stored.AuthorId,
        Status = stored.Status,
        PublishAt = stored.PublishAt,
        RedirectFrom = stored.RedirectFrom,
    };

    // A change made to the version just read, read again and made to the new one when someone
    // saved in between (edit_item, set_tags): three tries, then a conflict. The attempt answers
    // null when its save found a newer version.
    private static async Task<T> RebasingAsync<T>(Func<Task<T?>> attempt)
        where T : class
    {
        for (var tries = 1; ; tries++)
        {
            if (await attempt() is { } done)
            {
                return done;
            }

            if (tries == 3)
            {
                throw new McpException(Conflict);
            }
        }
    }

    // The item's own file: for a public item, the public copy.
    private async Task<OpenedItem> OpenAsync(string path, CancellationToken cancellationToken) =>
        Editable(await editor.OpenAsync(path, cancellationToken), path);

    // What the editor opens (ADR 0013): a public item's pending changes when it has some, else the item.
    private async Task<OpenedItem> OpenForEditingAsync(string path, CancellationToken cancellationToken) =>
        Editable(await editor.OpenForEditingAsync(path, cancellationToken), path);

    private OpenedItem Editable(OpenedItem? opened, string path) =>
        opened is not null && EditorRights.CanEdit(User(), opened.Draft.Kind, opened.Draft.AuthorId, isNew: false)
            ? opened
            : throw new McpException($"No post or page you may edit at {path}.");

    // firstLine: where the text starts in the file the app sent, so problems name its lines.
    private async Task<EditorSaved> SaveAsync(string? path, ContentDraft draft, string? version, string action, CancellationToken cancellationToken, int firstLine = 1) =>
        await TrySaveAsync(path, draft, version, action, cancellationToken, firstLine) ?? throw new McpException(Conflict);

    // As SaveAsync, but null when someone saved the item since the version given.
    private async Task<EditorSaved?> TrySaveAsync(string? path, ContentDraft draft, string? version, string action, CancellationToken cancellationToken, int firstLine = 1)
    {
        // An item that exists is saved at a version: a blank one would skip the check (F-0115).
        if (path is not null && string.IsNullOrWhiteSpace(version))
        {
            throw new McpException("Give the version from get_item (or from your last save).");
        }

        var user = User();
        // Another item's title and its earlier addresses only for an editor who may change it (T-0177).
        // A public item's changes wait in its pending copy; a status change off the site acts at
        // once (ADR 0013). Changes scheduled to go public keep their time only for an app that may
        // publish without asking: for others, what they save waits for an editor (Q-0014, F-0311).
        var mode = Has(user, Agents.OAuth.EditorBearerHandler.PublishClaim) && !Has(user, Agents.OAuth.EditorBearerHandler.AskBeforePublishingClaim)
            ? SaveMode.Pending
            : SaveMode.PendingUnscheduled;
        switch (await editor.SaveAsync(path, draft, version, firstLine, i => EditorRights.CanEdit(user, i.Kind, i.AuthorId, isNew: false), mode, cancellationToken))
        {
            case ContentSaved { Unchanged: true } same:
                // Nothing written, so nothing to audit (F-0174).
                return Describe(same);
            case ContentSaved saved:
                // Saved: the entry isn't stopped with the request, or the app would see an error for
                // a save that happened, and try again (F-0115). Changes that wait say so, and
                // changes undone are discarded (F-0320).
                var logged = saved.ChangesDropped ? AuditActions.ByApp + AuditActions.ChangesDiscarded
                    : saved.Pending ? AuditActions.ByApp + AuditActions.ChangesSaved
                    : action;
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), logged, EditorPrincipal.Via(user, saved.Path)), CancellationToken.None);
                if (saved.Unscheduled)
                {
                    // Pending changes lost their time, or a scheduled item became a draft (Q-0016).
                    var unscheduled = saved.Pending ? AuditActions.ChangesUnscheduled : AuditActions.StatusDraft;
                    await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), AuditActions.ByApp + unscheduled, EditorPrincipal.Via(user, saved.Path)), CancellationToken.None);
                }

                return Describe(saved);
            case ContentConflict { PublicChanged: true }:
                throw new McpException(PublicChanged);
            case ContentConflict:
                return null;
            case ContentInvalid invalid:
                throw new McpException(invalid.Message);
            default:
                // SaveOutcome is closed: a new case must be handled above, not reach here (F-0296).
                throw new System.Diagnostics.UnreachableException($"An unknown save outcome for {path ?? "a new item"}.");
        }
    }

    // The saved item as the reloaded catalog has it: public, or waiting with an unlisted preview;
    // changes to a public item that wait say so (ADR 0013).
    private EditorSaved Describe(ContentSaved saved)
    {
        var described = DescribeItem(saved);
        var said = saved switch
        {
            { Pending: true, Unscheduled: true } => $"{PendingNote} {(Has(User(), Agents.OAuth.EditorBearerHandler.PublishClaim) ? UnscheduledAsk : UnscheduledEdits)}",
            { Pending: true } => PendingNote,
            { Unscheduled: true } => Has(User(), Agents.OAuth.EditorBearerHandler.PublishClaim) ? UnscheduledItemAsk : UnscheduledItemEdits,
            { ChangesDropped: true } => ChangesDroppedNote,
            _ => null,
        };
        return said is null ? described
            : described with { PendingChanges = saved.Pending, Note = described.Note is { } note ? $"{note} {said}" : said };
    }

    private EditorSaved DescribeItem(ContentSaved saved)
    {
        var catalog = content.Current;
        var request = http.HttpContext!.Request;
        if (catalog.PublishedItems.FirstOrDefault(i => i.SourcePath == saved.Path) is { } item)
        {
            // A special page Site settings don't place is published but has no address, not "/" (F-0233).
            return ContentUrls.PathOf(item) is { Length: > 0 } path
                ? new EditorSaved(saved.Path, saved.ETag, StatusOf(item), urls.Absolute(request, path), null, saved.Unchanged)
                : new EditorSaved(saved.Path, saved.ETag, StatusOf(item), null, urls.Absolute(request, PreviewUrls.Of(item)), saved.Unchanged, NotPlaced);
        }

        return catalog.Unpublished.FirstOrDefault(i => i.SourcePath == saved.Path) is { } waiting
            ? new EditorSaved(saved.Path, saved.ETag, StatusOf(waiting), null, waiting.Status == ContentStatus.Archived ? null : urls.Absolute(request, PreviewUrls.Of(waiting)), saved.Unchanged)
            : new EditorSaved(saved.Path, saved.ETag, "draft", null, null, saved.Unchanged);
    }

    // The editor the token belongs to: EditorBearerHandler signed them in for this request.
    // Only an app an editor allowed, with its bearer token: the tools are served at /mcp/editor
    // alone (Names), and this keeps it so even for a tool left off that list, which /mcp would
    // otherwise run under a signed-in editor's cookie (T-0122).
    private ClaimsPrincipal User() => EditorPrincipal.From(http.HttpContext);

    // As on the admin lists: a scheduled item whose time has come is published.
    private string StatusOf(ContentItem item) => item.Status switch
    {
        ContentStatus.Draft => "draft",
        ContentStatus.Archived => "archived",
        ContentStatus.Scheduled when !item.IsPublicAt(time.GetUtcNow()) => "scheduled",
        _ => "published",
    };
}
