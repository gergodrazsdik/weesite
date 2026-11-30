using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Weesite.Content;
using Weesite.Web.Admin;

namespace Weesite.Web.Agents;

// A public item's pending changes (ADR 0013): saving a public item keeps its changes in a pending
// copy, and these publish or discard them.
internal sealed partial class EditorTools
{
    private const string NoChanges =
        "This item has no pending changes: only a public item's saves wait, and get_item says when they do (pendingChanges).";

    /// <summary>Publishes a public item's pending changes (ADR 0013).</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The changes' version, from get_item or the last save.</param>
    /// <param name="server">The request's server: what the client supports, to ask the editor (T-0198).</param>
    /// <param name="request">The tool call: the editor's answer, on a retry.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <returns>The item, public with the changes, and its new version.</returns>
    [McpServerTool(Name = "publish_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Publish a public item's pending changes: saving a published post or page (update_item, edit_item, set_tags) keeps its changes pending, and visitors see the public version until they're published. Give the version of the changes from get_item (pendingChanges: true) or your last save. A changed slug keeps the old address as a redirect from now. Refused when someone changed the changes since, or published another change to the item since they were started. Only for apps allowed to publish. If the editor asked to be asked first, it waits for their answer in the app; when they decline, nothing changes.")]
    public async Task<EditorSaved> PublishChangesAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version of the changes, from get_item or your last save.")] string version,
        McpServer server,
        RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        if (!Has(user, Agents.OAuth.EditorBearerHandler.PublishClaim))
        {
            throw new McpException(Has(user, Agents.OAuth.EditorBearerHandler.EditClaim) ? EditsOnly : DraftsOnly);
        }

        var stored = await OpenChangesAsync(path, version, cancellationToken);

        // As set_status asks before publishing (T-0198): at these changes' version only.
        if (Has(user, Agents.OAuth.EditorBearerHandler.AskBeforePublishingClaim))
        {
            await confirmations.ConfirmAsync(server, request, user, stored.Path, version, stored.Draft.Title, PublishConfirmations.Changes, null);
        }

        switch (await editor.PublishChangesAsync(path, version, i => EditorRights.CanEdit(user, i.Kind, i.AuthorId, isNew: false), cancellationToken))
        {
            case ContentSaved saved:
                // Made public: the entry isn't stopped with the request (F-0115).
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), AuditActions.ByApp + AuditActions.ChangesPublished, EditorPrincipal.Via(user, saved.Path)), CancellationToken.None);
                return Describe(saved);
            case ContentConflict { PublicChanged: true }:
                throw new McpException(PublicChanged);
            case ContentConflict:
                throw new McpException(Conflict);
            case ContentInvalid invalid:
                throw new McpException(invalid.Message);
            default:
                // SaveOutcome is closed: a new case must be handled above, not reach here (F-0296).
                throw new System.Diagnostics.UnreachableException($"An unknown outcome publishing the changes to {path}.");
        }
    }

    /// <summary>Schedules a published item's pending changes, or takes the time off them (T-0235).</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The changes' version, from get_item or the last save.</param>
    /// <param name="at">When they go public, with its offset; empty to take the time off.</param>
    /// <param name="server">The session, to ask the editor first.</param>
    /// <param name="request">The call, whose state carries the answer.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <returns>The changes, saved, and their new version.</returns>
    [McpServerTool(Name = "schedule_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Schedule a published item's pending changes to go public at a time, rather than with publish_changes now: the site publishes them then, unless someone changed the item since they were started. Saving the changes again keeps the time, except for an app the editor asked to ask first: its saves that change them take the time off (the answer's note says so), and scheduling them again asks again. Leave 'at' empty to take the time off, so they wait to be published again. Give the version of the changes from get_item (pendingChanges: true) or your last save. Only for apps allowed to publish; if the editor asked to be asked first, it waits for their answer in the app.")]
    public async Task<EditorSaved> ScheduleChangesAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version of the changes, from get_item or your last save.")] string version,
        [Description("When they go public, ISO 8601 with its offset, such as 2026-12-01T09:00:00+01:00; later than now. Empty to take the time off.")] string? at,
        McpServer server,
        RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        if (!Has(user, Agents.OAuth.EditorBearerHandler.PublishClaim))
        {
            throw new McpException(Has(user, Agents.OAuth.EditorBearerHandler.EditClaim) ? EditsOnly : DraftsOnly);
        }

        DateTimeOffset? when = null;
        if (!string.IsNullOrWhiteSpace(at))
        {
            when = ContentParser.TryParsePublishAt(at, out var parsed)
                ? parsed
                : throw new McpException("'at' isn't a date and time with its offset, such as 2026-12-01T09:00:00+01:00 or 2026-12-01T08:00:00Z.");
        }

        var stored = await OpenChangesAsync(path, version, cancellationToken);

        // Scheduling is publishing at a time: asked first as publish_changes is (T-0198).
        if (when is not null && Has(user, Agents.OAuth.EditorBearerHandler.AskBeforePublishingClaim))
        {
            await confirmations.ConfirmAsync(server, request, user, stored.Path, version, stored.Draft.Title, PublishConfirmations.Changes, when);
        }

        switch (await editor.ScheduleChangesAsync(path, version, when, cancellationToken))
        {
            case ContentSaved { Unchanged: true } same:
                return Describe(same);
            case ContentSaved saved:
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), AuditActions.ByApp + (when is null ? AuditActions.ChangesUnscheduled : AuditActions.ChangesScheduled), EditorPrincipal.Via(user, saved.Path)), CancellationToken.None);
                return Describe(saved);
            case ContentConflict:
                throw new McpException(Conflict);
            case ContentInvalid invalid:
                throw new McpException(invalid.Message);
            default:
                throw new System.Diagnostics.UnreachableException($"An unknown outcome scheduling the changes to {path}.");
        }
    }

    /// <summary>Discards a public item's pending changes (ADR 0013): the public version stays.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="version">The changes' version, from get_item or the last save.</param>
    /// <param name="cancellationToken">Cancels the change.</param>
    /// <returns>The item as public, and its version.</returns>
    [McpServerTool(Name = "discard_changes", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Discard a public item's pending changes: what visitors see stays as it is, and the changes are gone. Give the version of the changes from get_item (pendingChanges: true) or your last save; newer changes than that aren't discarded. Returns the public version, for the next save. For apps allowed edits.")]
    public async Task<EditorSaved> DiscardChangesAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The version of the changes, from get_item or your last save.")] string version,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        if (!Has(user, Agents.OAuth.EditorBearerHandler.EditClaim))
        {
            throw new McpException(DraftsOnly);
        }

        await OpenChangesAsync(path, version, cancellationToken);
        if (!await editor.DiscardChangesAsync(path, version, cancellationToken))
        {
            throw new McpException(Conflict);
        }

        // Discarded: the entry isn't stopped with the request (F-0115).
        await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), AuditActions.ByApp + AuditActions.ChangesDiscarded, EditorPrincipal.Via(user, path)), CancellationToken.None);
        var item = await OpenAsync(path, CancellationToken.None);
        return Describe(new ContentSaved(item.Path, item.ETag));
    }

    // An item's pending changes at the version the app has: none is an error of its own, and
    // another version is a conflict.
    private async Task<OpenedItem> OpenChangesAsync(string path, string version, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            throw new McpException("Give the version from get_item (or from your last save).");
        }

        var stored = await OpenForEditingAsync(path, cancellationToken);
        return !stored.Pending ? throw new McpException(NoChanges)
            : !string.Equals(stored.ETag, version, StringComparison.Ordinal) ? throw new McpException(Conflict)
            : stored;
    }
}
