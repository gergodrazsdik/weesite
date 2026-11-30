using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Weesite.Content;
using Weesite.Content.Media;
using Weesite.Web.Admin;
using Weesite.Web.Agents.OAuth;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>An upload address for one file (T-0137).</summary>
/// <param name="Url">Where to send the file.</param>
/// <param name="Method">The HTTP method: <c>PUT</c>.</param>
/// <param name="Authorization">The value of the <c>Authorization</c> header to send with it.</param>
/// <param name="ExpiresAt">When the address stops working (UTC, ISO 8601).</param>
/// <param name="MaxBytes">The largest file it takes.</param>
/// <param name="Curl">A curl command that sends the file, with a placeholder for its local path.</param>
internal sealed record EditorUploadAddress(string Url, string Method, string Authorization, string ExpiresAt, long MaxBytes, string Curl);

/// <summary>What <c>replace_media</c>'s rules say about replacing a file (F-0143, F-0315): closed, so a switch handles each case.</summary>
internal closed record ReplaceRule
{
    /// <summary>The app may replace it.</summary>
    internal sealed record Allowed : ReplaceRule;

    /// <summary>The app may replace it once the editor confirms in the app: public items use it, and they asked to be asked first.</summary>
    /// <param name="PublicUses">How many public posts and pages use it.</param>
    internal sealed record AskFirst(int PublicUses) : ReplaceRule;

    /// <summary>The app may not replace it.</summary>
    /// <param name="Reason">Why, for the app.</param>
    internal sealed record Refused(string Reason) : ReplaceRule;
}

/// <summary>
/// Upload addresses for the editor MCP endpoint (T-0137, ADR 0007 amendment of 2026-11-17): an app
/// asks for one with <c>create_media_upload</c> and sends the file with a plain HTTP <c>PUT</c>,
/// so the bytes don't pass through the model as base64. The token goes in the
/// <c>Authorization</c> header, not the address, so it stays out of request logs and traces. It
/// works once, for <see cref="Lifetime"/>, for the file name it was made for; revoking the app or
/// removing the editor ends it too. The file gets the same checks as every other upload. An
/// address can also replace a stored file (T-0138), under <c>replace_media</c>'s rules, checked
/// when the address is made and again when the file comes.
/// </summary>
internal sealed class MediaUploads(
    IUploadTicketStore uploads,
    IGrantStore grants,
    MediaLibrary media,
    EditorMediaWrites writes,
    ContentCatalogProvider content,
    IAuditLog audit,
    IEditorDirectory editors,
    IMemoryCache cache,
    SiteUrls urls,
    PublishConfirmations confirmations,
    TimeProvider time)
{
    /// <summary>The path files are sent to.</summary>
    public const string Path = "/mcp/editor/upload";

    /// <summary>The <c>Authorization</c> scheme of upload tokens.</summary>
    public const string Scheme = "Upload";

    /// <summary>How many unused addresses one app may hold at once.</summary>
    public const int MaxOpen = 5;

    /// <summary>The largest file an address takes: the editor's limit, as the bytes come as they are.</summary>
    public const long MaxBytes = MediaLibrary.MaxBytes;

    /// <summary>How long an address works.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The refusal to replace a file public items use, for an app that may not publish (F-0315).</summary>
    internal const string PublicNeedsPublishing =
        "Published posts or pages use this file, so replacing it changes what visitors see at once, and this app may not publish. "
        + "An editor replaces it in /admin, under Media (Replace); or connect the app again and allow publishing.";

    /// <summary>The refusal at upload when public items came to use the file after the address was made without asking (F-0315).</summary>
    internal const string AskAgain =
        "Published posts or pages use this file now, and you asked to be asked in the app before anything visitors see changes. "
        + "Ask for a new address with create_media_upload, which asks first.";

    /// <summary>Makes an upload address for the app and editor of the request.</summary>
    /// <param name="user">The editor, signed in with the app's access token.</param>
    /// <param name="request">The request, for the site's address.</param>
    /// <param name="fileName">The file name to store the upload under.</param>
    /// <param name="alt">An image's description; when replacing, empty keeps the old one's.</param>
    /// <param name="replaces">The stored file the upload replaces, or null for a new file.</param>
    /// <param name="server">The request's server, to ask the editor before replacing a file public items use.</param>
    /// <param name="call">The tool call, with the editor's answer on a retry.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>The address.</returns>
    public async Task<EditorUploadAddress> CreateAsync(ClaimsPrincipal user, HttpRequest request, string fileName, string? alt, string? replaces, McpServer server, RequestContext<CallToolRequestParams> call, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(request);
        fileName = (fileName ?? "").Trim();
        var extension = System.IO.Path.GetExtension(fileName);
        if (fileName.Length > 200)
        {
            throw new McpException("The file name is too long: give one of at most 200 characters.");
        }

        if (fileName.Length == 0 || !MediaLibrary.AllowedExtensions.Contains(extension))
        {
            throw new McpException($"Give a file name with one of these extensions: {string.Join(", ", MediaLibrary.AllowedExtensions.Order(StringComparer.Ordinal))}.");
        }

        alt = string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
        replaces = string.IsNullOrWhiteSpace(replaces) ? null : replaces.Trim();
        if (replaces is null && MediaLibrary.NeedsDescription(fileName, alt))
        {
            throw new McpException("Describe the image (alt): what does it show?");
        }

        // Refused now rather than after the upload, where the app would learn it only from curl;
        // and asked now, as nobody can be asked when the file comes (F-0315).
        var confirmed = false;
        if (replaces is not null)
        {
            var rule = RuleFor(content.Current, time.GetUtcNow(), user.IsInRole(nameof(EditorRole.Admin)), AccessOf(user), user.HasClaim(c => c.Type == EditorBearerHandler.AskBeforePublishingClaim), replaces);
            if (rule is ReplaceRule.Refused refused)
            {
                throw new McpException(refused.Reason);
            }

            var stored = (await media.ListAsync(cancellationToken)).FirstOrDefault(f => f.Name == replaces)
                ?? throw new McpException($"There's no file {replaces} to replace. list_media gives the stored names.");
            if (ImageProcessor.IsProcessable(fileName) != stored.IsImage)
            {
                throw new McpException(stored.IsImage
                    ? "Replace an image with an image (JPEG, PNG or WebP)."
                    : "Replace a file that isn't an image with another such file.");
            }

            if (rule is ReplaceRule.AskFirst ask)
            {
                await confirmations.ConfirmReplaceAsync(server, call, user, replaces, ReplaceVersion(stored, fileName, null), fileName, ask.PublicUses, "create_media_upload");
                confirmed = true;
            }
        }

        var grantId = user.FindFirstValue(EditorBearerHandler.GrantClaim) ?? throw new McpException("Not signed in.");
        var now = time.GetUtcNow();
        if (await uploads.CountUploadsAsync(grantId, now, cancellationToken) >= MaxOpen)
        {
            throw new McpException($"This app has {MaxOpen} upload addresses it hasn't used yet: use one, or wait until they expire ({Lifetime.TotalMinutes:0} minutes after each was made).");
        }

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        var expiresAt = now + Lifetime;
        var client = EditorPrincipal.App(user);
        await uploads.SaveUploadAsync(new MediaUploadTicket(OAuthTokens.Hash(token), grantId, EditorClaims.Email(user), client, fileName, alt, expiresAt, replaces, confirmed), cancellationToken);
        var target = replaces is null ? fileName : $"{fileName}, to replace {replaces}";
        await audit.WriteAsync(new AuditEntry(now, EditorClaims.Email(user), AuditActions.ByApp + AuditActions.UploadAddress, $"{target} (via {client})"), CancellationToken.None);

        var url = urls.Absolute(request, Path);
        var authorization = $"{Scheme} {token}";
        return new EditorUploadAddress(
            url,
            "PUT",
            authorization,
            expiresAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
            MaxBytes,
            $"curl --fail-with-body -T <local file> -H \"Authorization: {authorization}\" {url}");
    }

    /// <summary>Maps the upload endpoint.</summary>
    /// <param name="app">The app.</param>
    public static void Map(IEndpointRouteBuilder app) =>
        app.MapPut(Path, (HttpContext context, MediaUploads uploads) => uploads.ReceiveAsync(context))
            .WithMetadata(new RequestSizeLimitAttribute(MaxBytes + 1))
            .DisableAntiforgery();

    /// <summary>Takes a file sent to an upload address.</summary>
    /// <param name="context">The request.</param>
    /// <returns>The stored file as <c>upload_media</c> describes it (or the replacement, as <c>replace_media</c> does), or an error with a reason.</returns>
    internal async Task<IResult> ReceiveAsync(HttpContext context)
    {
        var request = context.Request;
        var cancellationToken = context.RequestAborted;

        // A cookie never counts: only the token, which only an app an editor allowed can get.
        var header = request.Headers.Authorization.ToString();
        if (!header.StartsWith(Scheme + " ", StringComparison.OrdinalIgnoreCase) || header[(Scheme.Length + 1)..].Trim() is not { Length: 43 } token)
        {
            return Error(StatusCodes.Status401Unauthorized, $"Send the Authorization header from create_media_upload: \"{Scheme} <token>\".");
        }

        // Checked before the address is used up, so a wrong request can be sent again correctly.
        if (request.ContentLength is not { } length)
        {
            return Error(StatusCodes.Status411LengthRequired, "Send the file's length (Content-Length), as curl -T does.");
        }

        if (length == 0)
        {
            return Error(StatusCodes.Status400BadRequest, "The file is empty: send its contents, as curl -T does.");
        }

        if (length > MaxBytes)
        {
            return Error(StatusCodes.Status413PayloadTooLarge, $"The file is larger than {MaxBytes / (1024 * 1024)} MB. Upload larger files in /admin, under Media.");
        }

        if (await uploads.TakeUploadAsync(OAuthTokens.Hash(token), cancellationToken) is not { } ticket)
        {
            // F-0323: after an answer that didn't arrive, the file may be stored already.
            return Error(StatusCodes.Status401Unauthorized, "This upload address is unknown or was used already. If an earlier upload to it got no answer, the file may be in Media already: check with list_media. Otherwise ask for a new address with create_media_upload.");
        }

        if (ticket.ExpiresAt <= time.GetUtcNow())
        {
            return Error(StatusCodes.Status401Unauthorized, "This upload address expired. Ask for a new one with create_media_upload.");
        }

        // The app's access and the editor's role as they are now, not as they were.
        if (await grants.FindGrantAsync(ticket.GrantId, cancellationToken) is not { } grant
            || !string.Equals(grant.Email, ticket.Email, StringComparison.OrdinalIgnoreCase)
            || (await SignIn.FindStatusAsync(cache, editors, ticket.Email, cancellationToken)).Role is not { } role)
        {
            return Error(StatusCodes.Status401Unauthorized, "The app's access ended. Connect it again, then ask for a new upload address.");
        }

        // replace_media's rules again: the role, the access or the file's uses may have changed. An
        // editor who asked to be asked was asked when the address was made, if public items used
        // the file then; nobody can be asked now (F-0315).
        if (ticket.Replaces is { } replaces)
        {
            switch (RuleFor(content.Current, time.GetUtcNow(), role == EditorRole.Admin, grant.Access, grant.AskBeforePublishing, replaces))
            {
                case ReplaceRule.Refused refused:
                    return Error(StatusCodes.Status403Forbidden, refused.Reason);
                case ReplaceRule.AskFirst when !ticket.ReplaceConfirmed:
                    return Error(StatusCodes.Status403Forbidden, AskAgain);
                case ReplaceRule.AskFirst:
                case ReplaceRule.Allowed:
                    break;
                default:
                    // ReplaceRule is closed: a new case must be handled above.
                    throw new System.Diagnostics.UnreachableException($"An unknown replace rule for {replaces}.");
            }
        }

        var data = new byte[length];
        try
        {
            await request.Body.ReadExactlyAsync(data, cancellationToken);
        }
        catch (EndOfStreamException)
        {
            return Error(StatusCodes.Status400BadRequest, "The file ended before its Content-Length. Ask for a new upload address and send it again.");
        }

        if (ticket.Replaces is not null)
        {
            return await ReplaceAsync(ticket, data, cancellationToken);
        }

        return await writes.UploadAsync(ticket.Email, ticket.ClientName, role == EditorRole.Admin, ticket.FileName, data, ticket.Alt, cancellationToken) switch
        {
            EditorUpload.Stored stored => Results.Json(stored.File, statusCode: StatusCodes.Status201Created),
            EditorUpload.Refused refused => Error(StatusCodes.Status422UnprocessableEntity, refused.Reason),
        };
    }

    /// <summary>
    /// Gets what <c>replace_media</c>'s rules (F-0143) say about a replacement: admins only, as the
    /// change reaches anyone's posts; never a file the site settings use (the logo, the favicon, the
    /// banner, the home page photo), as replacing it would change them and apps don't change site
    /// settings at any access level (T-0177); a file public posts or pages use (published, or
    /// scheduled and due, their pending changes included) only for an app allowed to publish, as
    /// visitors see the new file at once, and once the editor confirms when they asked to be asked
    /// first (F-0315, Q-0015); an app allowed drafts only, only when drafts alone use the file.
    /// Shared by <c>replace_media</c> and the upload addresses that replace, which check it when
    /// made and again when the file comes.
    /// </summary>
    /// <param name="catalog">The content, for the file's uses.</param>
    /// <param name="now">The time, for which items are public.</param>
    /// <param name="admin">Whether the editor is an admin.</param>
    /// <param name="access">What the editor let the app do.</param>
    /// <param name="askFirst">Whether they asked to be asked in the app before anything is published.</param>
    /// <param name="name">The stored file's name.</param>
    /// <returns>Allowed, allowed once the editor confirms, or refused with the reason.</returns>
    internal static ReplaceRule RuleFor(ContentCatalog catalog, DateTimeOffset now, bool admin, AppAccess access, bool askFirst, string name)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (!admin)
        {
            return new ReplaceRule.Refused("Only admins can replace files: the change reaches anyone's posts.");
        }

        if (MediaUses.SettingsKeys(catalog.Site, name) is { Count: > 0 } keys)
        {
            return new ReplaceRule.Refused($"Site settings use this file as the {string.Join(" and ", keys.Select(SettingName))}, and apps can't change site settings. "
                + "Replace it in /admin: choose the new file under Site settings, or use Replace under Media.");
        }

        // An item's pending changes count with it (ADR 0013): the replacement saves both copies.
        var uses = catalog.UsesOf(name);
        if (uses.Count(i => i.IsPublicAt(now)) is > 0 and var publicUses)
        {
            return access < AppAccess.Publish ? new ReplaceRule.Refused(PublicNeedsPublishing)
                : askFirst ? new ReplaceRule.AskFirst(publicUses)
                : new ReplaceRule.Allowed();
        }

        return access == AppAccess.Drafts && uses.Any(i => i.Status != ContentStatus.Draft)
            ? new ReplaceRule.Refused(EditorTools.DraftsOnly)
            : new ReplaceRule.Allowed();
    }

    /// <summary>What the editor let an app do, from its access token's claims.</summary>
    /// <param name="user">The editor, signed in with the app's token.</param>
    /// <returns>The access level.</returns>
    internal static AppAccess AccessOf(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(c => c.Type == EditorBearerHandler.PublishClaim) ? AppAccess.Publish
            : user.HasClaim(c => c.Type == EditorBearerHandler.EditClaim) ? AppAccess.Edit
            : AppAccess.Drafts;
    }

    /// <summary>
    /// The version a confirmation to replace a file is bound to (F-0315): the stored file, whether
    /// it's archived (as a finished replacement leaves it), and the file that replaces it, its
    /// bytes when they're known; so an answer can't be moved to another file or used for other bytes.
    /// </summary>
    /// <param name="stored">The stored file.</param>
    /// <param name="fileName">The new file's name.</param>
    /// <param name="data">The new file's bytes, or null for an upload address, made before they come.</param>
    /// <returns>The version.</returns>
    internal static string ReplaceVersion(MediaItem stored, string fileName, byte[]? data)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var bytes = data is null ? "" : Convert.ToHexString(SHA256.HashData(data));
        return Base64Url.EncodeToString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{stored.Name}\n{stored.IsArchived}\n{fileName}\n{bytes}")));
    }

    // A site.json key as a site setting's name in a sentence.
    private static string SettingName(string key) => key switch
    {
        "homePhoto" => "home page photo",
        _ => key,
    };

    private async Task<IResult> ReplaceAsync(MediaUploadTicket ticket, byte[] data, CancellationToken cancellationToken) =>
        await writes.ReplaceAsync(ticket.Email, ticket.ClientName, ticket.Replaces!, ticket.FileName, data, ticket.Alt, cancellationToken) switch
        {
            EditorReplacement.Replaced replaced => Results.Json(replaced.Result, statusCode: StatusCodes.Status201Created),
            EditorReplacement.Refused refused => Error(StatusCodes.Status422UnprocessableEntity, refused.Reason),
        };

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);
}
