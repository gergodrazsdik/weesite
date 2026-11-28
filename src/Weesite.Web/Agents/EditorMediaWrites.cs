using Weesite.Content;
using Weesite.Content.Media;
using Weesite.Web.Admin;

namespace Weesite.Web.Agents;

/// <summary>What an app's upload came to (T-0206): closed, so a switch handles both.</summary>
internal closed record EditorUpload
{
    /// <summary>The file is stored.</summary>
    /// <param name="File">It, and the Markdown that shows it.</param>
    internal sealed record Stored(EditorMedia File) : EditorUpload;

    /// <summary>Nothing was stored.</summary>
    /// <param name="Reason">Why, for the app.</param>
    internal sealed record Refused(string Reason) : EditorUpload;
}

/// <summary>What an app's replacement came to (T-0206): closed, so a switch handles both.</summary>
internal closed record EditorReplacement
{
    /// <summary>The new file is stored and what used the old one follows.</summary>
    /// <param name="Result">As <c>replace_media</c> returns it.</param>
    internal sealed record Replaced(EditorReplaced Result) : EditorReplacement;

    /// <summary>Nothing changed.</summary>
    /// <param name="Reason">Why, for the app.</param>
    internal sealed record Refused(string Reason) : EditorReplacement;
}

/// <summary>
/// Stores and replaces media for apps (T-0206), the one way <c>upload_media</c>,
/// <c>replace_media</c>, the one-time upload addresses and the MCP file uploads all do: the
/// library's checks, the audit entry that names the app, and the answer with the Markdown.
/// The checks each way in makes before it reads the file (the alt text, the replacing rights)
/// stay with it.
/// </summary>
/// <param name="media">The media library.</param>
/// <param name="replacer">Replaces a file everywhere it's used.</param>
/// <param name="content">The catalog, for an image's size.</param>
/// <param name="audit">The audit log.</param>
/// <param name="time">The clock.</param>
internal sealed class EditorMediaWrites(MediaLibrary media, MediaReplacer replacer, ContentCatalogProvider content, IAuditLog audit, TimeProvider time)
{
    /// <summary>Stores a new file.</summary>
    /// <param name="email">The editor the app works for.</param>
    /// <param name="app">The app's name, for the audit log.</param>
    /// <param name="isAdmin">Whether the editor is an admin, whose description replaces a stored one (T-0122).</param>
    /// <param name="fileName">The name it's uploaded with.</param>
    /// <param name="data">Its bytes.</param>
    /// <param name="alt">An image's description.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Stored, or refused with the library's reason.</returns>
    public async Task<EditorUpload> UploadAsync(string email, string app, bool isAdmin, string fileName, byte[] data, string? alt, CancellationToken cancellationToken)
    {
        var outcome = await media.UploadAsync(fileName, data, cancellationToken, alt, replaceDescription: isAdmin);
        if (outcome is not MediaUploaded uploaded)
        {
            return new EditorUpload.Refused(((MediaRejected)outcome).Reason);
        }

        await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), email, "mcp-media-uploaded", $"{uploaded.Item.Name} (via {app})"), CancellationToken.None);
        return new EditorUpload.Stored(Describe(uploaded.Item, alt));
    }

    /// <summary>Replaces a stored file (F-0143): a new address, and every item that used the old one follows.</summary>
    /// <param name="email">The editor the app works for.</param>
    /// <param name="app">The app's name, for the audit log.</param>
    /// <param name="oldName">The stored file's name.</param>
    /// <param name="fileName">The new file's name.</param>
    /// <param name="data">Its bytes.</param>
    /// <param name="alt">An image's description; null keeps the old one's.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>Replaced, or refused with the reason.</returns>
    public async Task<EditorReplacement> ReplaceAsync(string email, string app, string oldName, string fileName, byte[] data, string? alt, CancellationToken cancellationToken)
    {
        switch (await replacer.ReplaceAsync(oldName, fileName, data, alt, cancellationToken))
        {
            case ReplaceOutcome.Replaced replaced:
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), email, "mcp-media-replaced", $"{oldName} → {replaced.Item.Name} ({replaced.Updated.Count} items) (via {app})"), CancellationToken.None);
                return new EditorReplacement.Replaced(Describe(replaced, oldName));
            case ReplaceOutcome.Refused refused:
                return new EditorReplacement.Refused(refused.Reason);
            default:
                return new EditorReplacement.Refused("The file wasn't replaced.");
        }
    }

    /// <summary>Describes a stored file as the tools return it: its address, size and Markdown.</summary>
    /// <param name="item">The file.</param>
    /// <param name="alt">An image's description for the Markdown; null leaves a placeholder.</param>
    /// <returns>The file for the app.</returns>
    public EditorMedia Describe(MediaItem item, string? alt)
    {
        var link = MediaLinks.Describe(item, content.Current.Media, alt);
        return new EditorMedia(link.Name, link.Path, link.IsImage, link.Width, link.Height, link.Markdown);
    }

    // As replace_media returns it.
    private EditorReplaced Describe(ReplaceOutcome.Replaced replaced, string oldName) =>
        new(
            Describe(replaced.Item, null),
            replaced.Updated,
            replaced.Failed,
            replaced.Failed.Count == 0 ? $"{oldName} is archived." : $"{oldName} stays: the items in failed were saved by someone else meanwhile; replace it again.");
}
