using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Weesite.Content;
using Weesite.Content.Media;

namespace Weesite.Web.Admin;

/// <summary>
/// The media page's endpoints in one place (T-0203): uploading a file (<c>POST /admin/media</c>),
/// replacing one (<c>/admin/media/replace</c>), describing an image (<c>/admin/media/describe</c>),
/// deleting a file for good (<c>/admin/media/delete</c>, T-0110), archiving one or bringing it back
/// (<c>/admin/media/archive</c>, T-0111), and the stored files for the picker
/// (<c>GET /admin/media.json</c>). In the <c>/admin</c> group, which requires an editor; the
/// admin-only ones add the admin policy.
/// </summary>
internal static class MediaAdminEndpoints
{
    /// <summary>Maps the endpoints.</summary>
    /// <param name="app">The <c>/admin</c> group.</param>
    public static void MapMediaAdmin(this IEndpointRouteBuilder app)
    {
        MapUploads(app);
        MapDeleteAndArchive(app);
    }

    /// <summary>
    /// Maps <c>POST /admin/media</c>: a file upload from the media page or <c>ws-media-picker</c>
    /// (editors only, antiforgery-checked, at most <see cref="MediaLibrary.MaxBytes"/>). Images need
    /// their description, for the Markdown to paste. Redirects back with the outcome, or answers in
    /// JSON when asked to. Also maps <c>GET /admin/media.json</c>, the stored files for the picker.
    /// </summary>
    /// <param name="app">The app.</param>
    private static void MapUploads(IEndpointRouteBuilder app)
    {
        app.MapPost("/media", async (IFormFile? file, [FromForm] string? alt, HttpContext context, MediaLibrary library, ContentCatalogProvider content, IAuditLog audit, TimeProvider time) =>
        {
            // A browser form gets a redirect back to the media page; ws-media-picker asks for JSON.
            var json = context.Request.Headers.Accept.ToString().Contains("application/json", StringComparison.OrdinalIgnoreCase);
            IResult Refuse(string reason) => json
                ? Results.Json(new { error = reason }, statusCode: StatusCodes.Status400BadRequest)
                : Results.Redirect("/admin/media?error=" + AdminNotices.Seal(context, reason));

            if (file is null)
            {
                return Refuse("Choose a file to upload.");
            }

            if (file.Length == 0)
            {
                return Refuse("The file is empty.");
            }

            if (file.Length > MediaLibrary.MaxBytes)
            {
                return Refuse("The file is larger than 20 MB.");
            }

            if (MediaLibrary.NeedsDescription(file.FileName, alt))
            {
                return Refuse("Describe the image (alt text): what does it show?");
            }

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, context.RequestAborted);
            var outcome = await library.UploadAsync(file.FileName, buffer.ToArray(), context.RequestAborted, alt, replaceDescription: context.User.IsInRole(nameof(EditorRole.Admin)));
            if (outcome is not MediaUploaded uploaded)
            {
                return Refuse(((MediaRejected)outcome).Reason);
            }

            var actor = EditorClaims.Email(context.User);
            // Stored: the audit entry isn't stopped with the request (F-0248).
            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), actor, AuditActions.MediaUploaded, uploaded.Item.Name), CancellationToken.None);
            return json
                ? Results.Json(MediaLinks.Describe(uploaded.Item, content.Current.Media, alt))
                : Results.Redirect($"/admin/media?uploaded={Uri.EscapeDataString(uploaded.Item.Name)}");
        })
        .WithMetadata(new RequestSizeLimitAttribute(MediaLibrary.MaxBytes + (1024 * 1024)))
        .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MediaLibrary.MaxBytes + (1024 * 1024) });

        // Replacing a file (F-0143), admins only, as it changes anyone's posts: from ReplaceMedia.
        app.MapPost("/media/replace", async (IFormFile? file, [FromForm] string? name, [FromForm] string? alt, [FromForm] string? back, HttpContext context, MediaReplacer replacer, IAuditLog audit, TimeProvider time) =>
        {
            var list = MediaList(back);
            // An error is free text, so it's sealed (T-0177); the replaced file's name is checked by the page.
            string Notice(string key, string value) => $"{list}{(list.Contains('?', StringComparison.Ordinal) ? '&' : '?')}{key}={(key == "error" ? AdminNotices.Seal(context, value) : Uri.EscapeDataString(value))}";
            if (name is null || !MediaIndex.IsMediaName(name))
            {
                return Results.Redirect(list);
            }

            if (file is null || file.Length == 0 || file.Length > MediaLibrary.MaxBytes)
            {
                return Results.Redirect(Notice("error", "Choose a file of up to 20 MB to replace it with."));
            }

            using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, context.RequestAborted);
            switch (await replacer.ReplaceAsync(name, file.FileName, buffer.ToArray(), alt, context.RequestAborted))
            {
                case ReplaceOutcome.Refused refused:
                    return Results.Redirect(Notice("error", refused.Reason));
                case ReplaceOutcome.Replaced replaced:
                    await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), AuditActions.MediaReplaced, $"{name} → {replaced.Item.Name} ({replaced.Updated.Count} items)"), CancellationToken.None);
                    return Results.Redirect(replaced.Failed.Count == 0
                        ? Notice("replaced", $"{replaced.Item.Name}|{replaced.Updated.Count}")
                        : Notice("error", $"Stored as {replaced.Item.Name}, but these were saved by someone else meanwhile and still use {name}, which stays: {string.Join(", ", replaced.Failed)}. Replace it again."));
            }

            // Closed: the two cases above are all there are.
            throw new System.Diagnostics.UnreachableException();
        })
        .RequireAuthorization(EditorClaims.AdminPolicy)
        .WithMetadata(new RequestSizeLimitAttribute(MediaLibrary.MaxBytes + (1024 * 1024)))
        .WithMetadata(new RequestFormLimitsAttribute { MultipartBodyLengthLimit = MediaLibrary.MaxBytes + (1024 * 1024) });

        // A stored image's description, changed without a new file (U-47), admins only, as only an
        // admin's upload replaces one. Posts and pages that use the image keep the description they
        // were written with; this is the one offered when it's chosen again.
        app.MapPost("/media/describe", async ([FromForm] string? name, [FromForm] string? alt, [FromForm] string? back, HttpContext context, MediaLibrary library, IAuditLog audit, TimeProvider time) =>
        {
            var list = MediaList(back);
            var cancel = context.RequestAborted;
            if (name is null || !MediaIndex.IsMediaName(name) || (await library.ListAsync(cancel)).FirstOrDefault(f => f.Name == name) is not { IsImage: true })
            {
                return Results.Redirect(list);
            }

            if (string.IsNullOrWhiteSpace(alt))
            {
                return Results.Redirect(WithNotice(list, "error", AdminNotices.Seal(context, "Describe the image (alt text): what does it show?"), escaped: true));
            }

            var described = await library.SetDescriptionAsync(name, alt, cancel);
            if (described == SettingsSaveResult.Unreadable)
            {
                return Results.Redirect(WithNotice(list, "error", AdminNotices.Seal(context, MediaSettingsUnreadable), escaped: true));
            }

            if (described == SettingsSaveResult.Conflict)
            {
                // Unchanged, or changed by someone else at the same moment: what's stored shows either way.
                var now = (await library.ListAsync(cancel)).FirstOrDefault(f => f.Name == name)?.Alt;
                return string.Equals(now, alt.Trim(), StringComparison.Ordinal)
                    ? Results.Redirect(WithNotice(list, "described", name))
                    : Results.Redirect(WithNotice(list, "error", AdminNotices.Seal(context, "Someone else changed the descriptions at the same moment; try again."), escaped: true));
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), AuditActions.MediaDescribed, name), CancellationToken.None);
            return Results.Redirect(WithNotice(list, "described", name));
        })
        .RequireAuthorization(EditorClaims.AdminPolicy);

        app.MapGet("/media.json", async (HttpContext context, MediaLibrary library, ContentCatalogProvider content) =>
        {
            // Archived files stay served but aren't offered for new posts (T-0111).
            var items = await library.ListAsync(context.RequestAborted);
            return Results.Json(items.Where(i => !i.IsArchived).Select(i => MediaLinks.Describe(i, content.Current.Media, null)));
        });
    }

    private static void MapDeleteAndArchive(IEndpointRouteBuilder app)
    {
        // Admins only: a file can be used by anyone's posts.
        app.MapPost("/media/delete", async (
            [FromForm] string name,
            [FromForm] string? confirm,
            [FromForm] string? back,
            HttpContext context,
            MediaLibrary library,
            IAuditLog audit,
            TimeProvider time) =>
        {
            var cancel = context.RequestAborted;
            var list = MediaList(back);
            if (!MediaEndpoint.IsValidName(name))
            {
                return Results.Redirect(list);
            }

            var again = $"/admin/media/delete?name={Uri.EscapeDataString(name)}&back={Uri.EscapeDataString(list)}";
            if (!string.Equals(confirm?.Trim(), name, StringComparison.Ordinal))
            {
                return Results.Redirect(again + "&error=confirm");
            }

            var deleted = await library.DeleteAsync(name, cancel);
            if (deleted == 0)
            {
                return Results.Redirect(again + "&error=changed");
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Actor(context), AuditActions.MediaDeleted, $"{name} ({deleted.ToString(CultureInfo.InvariantCulture)} {(deleted == 1 ? "file" : "files")})"), CancellationToken.None);
            return Results.Redirect(WithNotice(list, "deleted", name));
        })
        .RequireAuthorization(EditorClaims.AdminPolicy);

        // Archiving a file (T-0111) or bringing it back, admins only. Archiving asks first on its
        // own page (ArchiveMedia) when posts or pages still use the file; unarchiving doesn't ask.
        app.MapPost("/media/archive", async (
            [FromForm] string name,
            [FromForm] bool archived,
            [FromForm] string? back,
            HttpContext context,
            MediaLibrary library,
            IAuditLog audit,
            TimeProvider time) =>
        {
            var cancel = context.RequestAborted;
            var list = MediaList(back);
            if (!MediaEndpoint.IsValidName(name) || !(await library.ListAsync(cancel)).Any(f => f.Name == name))
            {
                return Results.Redirect(list);
            }

            var saved = await library.SetArchivedAsync(name, archived, cancel);
            if (saved == SettingsSaveResult.Unreadable)
            {
                return Results.Redirect(WithNotice(list, "error", AdminNotices.Seal(context, MediaSettingsUnreadable), escaped: true));
            }

            if (saved == SettingsSaveResult.Conflict)
            {
                return Results.Redirect(WithNotice(list, "error", AdminNotices.Seal(context, "Someone else changed the archived files at the same moment; try again."), escaped: true));
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Actor(context), archived ? AuditActions.MediaArchived : AuditActions.MediaUnarchived, name), CancellationToken.None);
            return Results.Redirect(WithNotice(list, archived ? "archived" : "unarchived", name));
        })
        .RequireAuthorization(EditorClaims.AdminPolicy);
    }

    /// <summary>
    /// Gets the media list to go back to, with its filter and tab (F-0096): a <c>/admin/media</c>
    /// address from the request, or the plain list for anything else.
    /// </summary>
    /// <param name="back">The address the list had, if any.</param>
    /// <returns>A local media list address.</returns>
    public static string MediaList(string? back) =>
        back is not null && (back == "/admin/media" || back.StartsWith("/admin/media?", StringComparison.Ordinal))
            && !back.Contains("//", StringComparison.Ordinal) && !back.Contains('\\', StringComparison.Ordinal)
            ? back
            : "/admin/media";

    /// <summary>The notice when <c>settings/media.json</c> doesn't parse, so archiving or describing a file wrote nothing (F-0270).</summary>
    internal const string MediaSettingsUnreadable = "The stored media settings (settings/media.json) can't be read, so nothing was saved: saving would remove every description and archived file in it. Whoever runs the site can fix the file, or restore an earlier version of it in storage; then try again.";

    // The list's address with an outcome for its notice, in place of an earlier one.
    internal static string WithNotice(string list, string key, string value, bool escaped = false)
    {
        var at = list.IndexOf('?', StringComparison.Ordinal);
        var kept = at < 0 ? [] : list[(at + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p.StartsWith("q=", StringComparison.Ordinal) || p.StartsWith("show=", StringComparison.Ordinal) || p.StartsWith("page=", StringComparison.Ordinal));
        return "/admin/media?" + string.Join('&', [.. kept, $"{key}={(escaped ? value : Uri.EscapeDataString(value))}"]);
    }

    private static string Actor(HttpContext context) => EditorClaims.Email(context.User);
}
