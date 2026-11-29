using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Weesite.Content;
using Weesite.Web.Admin;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>A stored version of an item (F-0124).</summary>
/// <param name="Version">Its ID, for get_version_diff.</param>
/// <param name="SavedAt">When it was saved (UTC, ISO 8601).</param>
/// <param name="IsCurrent">Whether it's the version the site has now.</param>
internal sealed record EditorVersion(string Version, string SavedAt, bool IsCurrent);

// A saved item's preview link, and its stored versions.
internal sealed partial class EditorTools
{
    /// <summary>Makes a link to a saved item's preview page that works without signing in (T-0187).</summary>
    /// <param name="path">Its path.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The link, or the public address of a public item.</returns>
    [McpServerTool(Name = "create_preview_link", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Get a link to a saved post's or page's preview page that you can open in a browser or fetch without signing in, to see it as visitors will: the site's layout, styles, images and code highlighting. It shows the last saved version, so save first, and reload it after each save. It works for an hour, for anyone who has it, until this app is disconnected: don't share it. For an item that's already public it gives its public address, or, when it has pending changes, a link that shows them. Not for archived items. (preview_item's previewUrl needs a browser signed in to /admin.)")]
    public async Task<EditorPreviewLink> CreatePreviewLinkAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        CancellationToken cancellationToken)
    {
        var user = User();
        var stored = await OpenAsync(path, cancellationToken);
        var catalog = content.Current;
        var request = http.HttpContext!.Request;
        var item = catalog.AllItems.FirstOrDefault(i => i.SourcePath == stored.Path)
            ?? throw new McpException($"No post or page you may edit at {path}.");
        if (item.Status == ContentStatus.Archived)
        {
            throw new McpException("This item is archived: it has no preview. Bring it back as a draft in /admin first.");
        }

        // A public item's pending changes get a link; without them its address shows it (ADR 0013).
        var pending = !catalog.Unpublished.Contains(item) && catalog.PendingOf(item.SourcePath) is not null;
        if (!pending && !catalog.Unpublished.Contains(item) && ContentUrls.PathOf(item) is { Length: > 0 } address)
        {
            return new EditorPreviewLink(urls.Absolute(request, address), null, "The item is public: this is its address.");
        }

        var (link, expiresAt) = links.Create(user, item.SourcePath);
        await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Email(user), AuditActions.ByApp + AuditActions.PreviewLink, EditorPrincipal.Via(user, item.SourcePath)), CancellationToken.None);
        return new EditorPreviewLink(
            urls.Absolute(request, link),
            expiresAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            pending
                ? "The item's pending changes as last saved, which visitors don't see yet, without signing in, until expiresAt. It needs no cookies; reload it after each save. Once the changes are published or discarded, it shows the public page."
                : "The preview page as last saved, without signing in, until expiresAt. It needs no cookies; reload it after each save.");
    }

    /// <summary>Lists an item's stored versions.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="changes">Whether to list the saves of its pending changes instead (T-0233).</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>Newest first.</returns>
    [McpServerTool(Name = "list_versions", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List a post's or page's stored versions, newest first: each version's ID, when it was saved (UTC) and whether it's the current one. Every save, in /admin or by an app, keeps one. Use get_version_diff to see what changed. These are the published versions; with changes: true, the saves of the changes that wait to be published instead.")]
    public async Task<IReadOnlyList<EditorVersion>> ListVersionsAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("True for the saves of the item's changes that wait to be published, rather than its published versions.")] bool changes = false,
        CancellationToken cancellationToken = default)
    {
        var stored = await OpenAsync(path, cancellationToken);
        var versions = changes ? await editor.PendingRevisionsAsync(stored.Path, cancellationToken) : await editor.RevisionsAsync(stored.Path, cancellationToken);
        return [.. versions.Select(r =>
            new EditorVersion(r.VersionId, r.SavedAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), r.IsCurrent))];
    }

    /// <summary>Compares two versions of an item.</summary>
    /// <param name="path">Its path.</param>
    /// <param name="from">The older version, or <c>published</c> for the published version against the pending changes.</param>
    /// <param name="to">The newer version; the current one when left out.</param>
    /// <param name="changes">Whether the versions are of its pending changes (T-0233).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The changed lines with three around each.</returns>
    [McpServerTool(Name = "get_version_diff", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Show what changed in a post or page between two versions from list_versions: the changed lines of the whole file (front matter and text) with three unchanged lines around each, as a unified diff: '+ ' added, '- ' removed, '  ' unchanged, '…' for lines left out. Leave out 'to' to compare with the current version. For an item whose changes wait to be published, from: \"published\" compares the published version with those changes, and changes: true takes the IDs of their saves (list_versions with changes: true), compared with their latest unless 'to' says otherwise.")]
    public async Task<string> GetVersionDiffAsync(
        [Description("The item's path, such as posts/hello-world.md.")] string path,
        [Description("The older version's ID, from list_versions; or \"published\" for the published version, against the changes that wait.")] string from,
        [Description("The newer version's ID; leave it out for the current version.")] string? to = null,
        [Description("True when the IDs are of the saves of the changes that wait (list_versions with changes: true).")] bool changes = false,
        CancellationToken cancellationToken = default)
    {
        var stored = await OpenAsync(path, cancellationToken);
        ContentDraft before;
        ContentDraft after;
        if (from == "published")
        {
            // The published version against the changes that wait (T-0233).
            var waiting = await OpenForEditingAsync(path, cancellationToken);
            if (!waiting.Pending)
            {
                throw new McpException($"{path} has no changes waiting to be published: there's nothing to compare the published version with.");
            }

            (before, after) = (stored.Draft, waiting.Draft);
        }
        else
        {
            // The changes' saves compare with their latest save; the published versions with the item.
            var latest = changes
                ? (await OpenForEditingAsync(path, cancellationToken)) is { Pending: true } waiting ? waiting.Draft : throw new McpException($"{path} has no changes waiting to be published.")
                : stored.Draft;
            before = await editor.OpenRevisionAsync(stored.Path, from, changes, cancellationToken)
                ?? throw new McpException($"No version {from} of {path}: take an ID from list_versions{(changes ? " with changes: true" : "")}.");
            after = string.IsNullOrWhiteSpace(to)
                ? latest
                : await editor.OpenRevisionAsync(stored.Path, to, changes, cancellationToken) ?? throw new McpException($"No version {to} of {path}: take an ID from list_versions{(changes ? " with changes: true" : "")}.");
        }

        var lines = LineDiff.Compare(before.ToMarkdown(), after.ToMarkdown())
            ?? throw new McpException($"The versions are longer than {LineDiff.MaxLines} lines, too long to compare here; compare them on the item's versions page.");
        return lines.All(l => l.Kind == DiffKind.Same) ? "The two versions are the same." : LineDiff.Text(LineDiff.Around(lines, 3));
    }
}
