using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Weesite.Content.Media;
using Weesite.Web.Admin;

namespace Weesite.Web.Agents;

/// <summary>A file in Media.</summary>
/// <param name="Name">Its name.</param>
/// <param name="Path">Its address on the site, such as <c>/media/abc123-photo.jpg</c>.</param>
/// <param name="IsImage">Whether it's an image.</param>
/// <param name="Width">The width of an image, in pixels.</param>
/// <param name="Height">The height of an image, in pixels.</param>
/// <param name="Markdown">The Markdown that shows it in a post; an image's alt text is a placeholder to replace.</param>
internal sealed record EditorMedia(string Name, string Path, bool IsImage, int? Width, int? Height, string Markdown);

/// <summary>A page of list_media (F-0163).</summary>
/// <param name="Files">The files on this page.</param>
/// <param name="Total">How many files match, on all pages.</param>
/// <param name="NextOffset">The offset of the next page, or null on the last one.</param>
internal sealed record EditorMediaPage(IReadOnlyList<EditorMedia> Files, int Total, int? NextOffset);

/// <summary>A replaced media file (F-0143).</summary>
/// <param name="File">The new file.</param>
/// <param name="Updated">The posts and pages now using it, by path.</param>
/// <param name="Failed">Those that still use the old file, by path.</param>
/// <param name="Note">What became of the old file.</param>
internal sealed record EditorReplaced(EditorMedia File, IReadOnlyList<string> Updated, IReadOnlyList<string> Failed, string Note);

// The media tools: list, upload and replace the files in Media.
internal sealed partial class EditorTools
{
    /// <summary>
    /// The largest file upload_media takes: 10 MB, half the editor's. The file comes as base64 in
    /// JSON, so the request holds it several times over before libvips decodes it (F-0066).
    /// </summary>
    public const int MaxUploadBytes = 10 * 1024 * 1024;

    /// <summary>Lists the files in Media.</summary>
    /// <param name="query">Only files whose name contains this.</param>
    /// <param name="limit">The most files to return.</param>
    /// <param name="offset">How many matching files to skip, for the next page.</param>
    /// <param name="cancellationToken">Cancels the listing.</param>
    /// <returns>A page of the files.</returns>
    [McpServerTool(Name = "list_media", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("List the images and files in Media that can go in a post: name, address, size of images, and the Markdown that shows each (replace an image's placeholder alt text with what it shows). Returns a page: total says how many match, and nextOffset, when there are more, is the offset to ask for next.")]
    public async Task<EditorMediaPage> ListMediaAsync(
        [Description("Only files whose name contains this text.")] string? query = null,
        [Description("The most files to return, 1 to 200.")] int limit = 50,
        [Description("How many matching files to skip: the nextOffset of the previous page.")] int offset = 0,
        CancellationToken cancellationToken = default)
    {
        var files = await media.ListAsync(cancellationToken);
        var index = content.Current.Media;
        var matching = files
            .Where(f => !f.IsArchived && (string.IsNullOrWhiteSpace(query) || f.Name.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var (skip, take) = Page(offset, limit);
        List<EditorMedia> page = [.. matching
            .Skip(skip)
            .Take(take)
            .Select(f => MediaLinks.Describe(f, index, null))
            .Select(l => new EditorMedia(l.Name, l.Path, l.IsImage, l.Width, l.Height, l.Markdown))];
        return new EditorMediaPage(page, matching.Count, NextOffset(skip, page.Count, matching.Count));
    }

    /// <summary>Uploads a file to Media.</summary>
    /// <param name="fileName">Its name, with an extension Media accepts.</param>
    /// <param name="contentBase64">Its bytes, base64.</param>
    /// <param name="alt">What an image shows.</param>
    /// <param name="cancellationToken">Cancels the upload.</param>
    /// <returns>The stored file and the Markdown that shows it.</returns>
    [McpServerTool(Name = "upload_media", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Upload an image (JPEG, PNG, WebP) or a file (PDF, SVG, text, Markdown, CSV, JSON, YAML, TOML, ZIP) of up to 10 MB to Media, as base64. Every character of the base64 passes through you, so use it for tiny files only; for anything larger, use create_media_upload if you can run commands that reach this site. Images lose their metadata (camera, location) and get smaller WebP copies. Returns the Markdown to put in a post; an image needs alt, a description of what it shows.")]
    public async Task<EditorMedia> UploadMediaAsync(
        [Description("The file name with its extension, such as harbour-at-dusk.jpg.")] string fileName,
        [Description("The file's bytes, base64-encoded.")] string contentBase64,
        [Description("For images: what it shows, for people who can't see it.")] string? alt = null,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        if (MediaLibrary.NeedsDescription(fileName, alt))
        {
            throw new McpException("Describe the image (alt): what does it show?");
        }

        var data = Decode(contentBase64, "Upload");
        return await writes.UploadAsync(Email(user), EditorPrincipal.App(user), user.IsInRole(nameof(EditorRole.Admin)), fileName, data, alt, cancellationToken) switch
        {
            EditorUpload.Stored stored => stored.File,
            EditorUpload.Refused refused => throw new McpException(refused.Reason),
        };
    }

    /// <summary>Makes a one-time upload address (T-0137), so a file's bytes needn't pass through the model.</summary>
    /// <param name="fileName">The file name, with its extension.</param>
    /// <param name="server">The request's server: what the client supports, to ask the editor before replacing (F-0315).</param>
    /// <param name="request">The tool call: the editor's answer, on a retry.</param>
    /// <param name="alt">What an image shows.</param>
    /// <param name="replaces">The stored file the upload replaces (T-0138), or empty for a new file.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The address, the header to send, and a curl command.</returns>
    /// <remarks>Destructive: an address can replace a file, which changes posts and archives the old file.</remarks>
    [McpServerTool(Name = "create_media_upload", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Get a one-time address to upload an image (JPEG, PNG, WebP) or a file (PDF, SVG, text, Markdown, CSV, JSON, YAML, TOML, ZIP) of up to 20 MB to Media without passing its bytes through this conversation: send the file with an HTTP PUT from a shell, such as the curl command returned, with its Authorization header. Use it for anything but tiny files when you can run commands that reach this site; otherwise use upload_media. The address works once, for 10 minutes, and stores the file under this file name; the PUT's answer is the stored file and its Markdown, as from upload_media. Images lose their metadata (camera, location) and get smaller WebP copies; an image needs alt, a description of what it shows. With replaces, the file replaces a stored one as replace_media does, under its rules, and the PUT's answer is replace_media's; if the editor asked to be asked first, they're asked here, before the address is made.")]
    public async Task<EditorUploadAddress> CreateMediaUploadAsync(
        [Description("The file name with its extension, such as harbour-at-dusk.jpg.")] string fileName,
        McpServer server,
        RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request,
        [Description("For images: what it shows, for people who can't see it. When replacing, leave it out to keep the old description.")] string? alt = null,
        [Description("To replace a stored file instead of adding one: its name from list_media, such as 1a2b3c4d5e6f-chart.png. Admins only. A file published posts or pages use (their pending changes too) needs an app allowed to publish, as visitors see the new file at once; an app allowed drafts only can do it only when drafts alone use the file. Never a file Site settings use (the logo, favicon, banner or home page photo): the editor changes those in /admin.")] string? replaces = null,
        CancellationToken cancellationToken = default) =>
        await uploads.CreateAsync(User(), http.HttpContext!.Request, fileName, alt, replaces, server, request, cancellationToken);

    /// <summary>Replaces a media file (F-0143): a new address, and every item that used the old one follows.</summary>
    /// <param name="name">The stored file's name.</param>
    /// <param name="fileName">The new file's name, with its extension.</param>
    /// <param name="contentBase64">The new file's bytes, base64-encoded.</param>
    /// <param name="server">The request's server: what the client supports, to ask the editor first (F-0315).</param>
    /// <param name="request">The tool call: the editor's answer, on a retry.</param>
    /// <param name="alt">An image's description; left out, the old one's stays.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The new file and the items changed.</returns>
    [McpServerTool(Name = "replace_media", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Replace a file in Media with a new one, such as an image you're still working on: the new file gets its own address (stored files never change, as browsers keep them for a year), every post and page that used the old address is saved with the new one as a new version, and the old file is archived. An image is replaced by an image. Admins only. A file published posts or pages use (their pending changes too) changes what visitors see at once, so it needs an app allowed to publish, and if the editor asked to be asked first, it waits for their answer in the app; when they decline, nothing changes. An app allowed drafts only can do it only when drafts alone use the file. Never a file Site settings use (the logo, favicon, banner or home page photo): the editor changes those in /admin. Up to 10 MB, sent as base64, so tiny files only: for anything larger, use create_media_upload with replaces if you can run commands that reach this site.")]
    public async Task<EditorReplaced> ReplaceMediaAsync(
        [Description("The stored file's name, from list_media, such as 1a2b3c4d5e6f-chart.png.")] string name,
        [Description("The new file's name with its extension, such as chart.png.")] string fileName,
        [Description("The new file's bytes, base64-encoded.")] string contentBase64,
        McpServer server,
        RequestContext<ModelContextProtocol.Protocol.CallToolRequestParams> request,
        [Description("For images: what the new one shows; leave it out to keep the old description.")] string? alt = null,
        CancellationToken cancellationToken = default)
    {
        var user = User();
        var rule = MediaUploads.RuleFor(content.Current, time.GetUtcNow(), user.IsInRole(nameof(EditorRole.Admin)), MediaUploads.AccessOf(user), Has(user, Agents.OAuth.EditorBearerHandler.AskBeforePublishingClaim), name);
        if (rule is ReplaceRule.Refused refused)
        {
            throw new McpException(refused.Reason);
        }

        var data = Decode(contentBase64, "Replace");

        // Public items use the file and the editor asked to be asked (F-0315): for these bytes only.
        if (rule is ReplaceRule.AskFirst ask && (await media.ListAsync(cancellationToken)).FirstOrDefault(f => f.Name == name) is { } stored)
        {
            await confirmations.ConfirmReplaceAsync(server, request, user, name, MediaUploads.ReplaceVersion(stored, fileName, data), fileName, ask.PublicUses, "replace_media");
        }

        return await writes.ReplaceAsync(Email(user), EditorPrincipal.App(user), name, fileName, data, alt, cancellationToken) switch
        {
            EditorReplacement.Replaced replaced => replaced.Result,
            EditorReplacement.Refused failed => throw new McpException(failed.Reason),
        };
    }

    // A file sent as base64 to upload_media or replace_media, refused before decoding when it's
    // too long (base64 takes four characters for every three bytes), and when it's empty.
    private static byte[] Decode(string contentBase64, string verb)
    {
        if (contentBase64.Length > ((MaxUploadBytes + 2) / 3 * 4) + 4)
        {
            throw new McpException($"The file is larger than 10 MB. {verb} it in /admin, under Media, instead.");
        }

        byte[] data;
        try
        {
            data = Convert.FromBase64String(contentBase64);
        }
        catch (FormatException)
        {
            throw new McpException("contentBase64 isn't valid base64.");
        }

        return data.Length == 0 ? throw new McpException("The file is empty.")
            : data.Length > MaxUploadBytes ? throw new McpException($"The file is larger than 10 MB. {verb} it in /admin, under Media, instead.")
            : data;
    }
}
