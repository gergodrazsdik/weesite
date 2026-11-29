using Microsoft.AspNetCore.Mvc;
using Weesite.Content;

namespace Weesite.Web.Admin;

/// <summary>
/// Discarding a public item's pending changes (ADR 0013): <c>POST /admin/edit/discard</c>, from the
/// edit page's notice. It needs an antiforgery token (a form field binds, so it's checked) and the
/// confirm dialog's field (<see cref="Confirmation"/>), as the changes can't be brought back, and
/// the pending copy's ETag as the editor opened it, so newer changes aren't discarded. Rights like
/// editing; audited. Publishing them is the edit form's Save and publish.
/// </summary>
internal static class PendingChangesEndpoints
{
    /// <summary>Maps the endpoint.</summary>
    /// <param name="app">The admin group.</param>
    public static void MapPendingChanges(IEndpointRouteBuilder app) =>
        app.MapPost("/edit/discard", async (
            [FromForm] string path,
            [FromForm] string etag,
            HttpContext context,
            ContentEditor editor,
            ContentCatalogProvider content,
            IAuditLog audit,
            TimeProvider time) =>
        {
            // Only an item the site knows: the catalog gives the path, so nothing from the request
            // reaches the store as one. One the editor may not change gets the same answer (T-0177).
            if (content.Current.AllItems.FirstOrDefault(i => i.SourcePath == path) is not { } item
                || await editor.OpenAsync(item.SourcePath, context.RequestAborted) is not { } opened
                || !EditorRights.CanEdit(context.User, opened.Draft.Kind, opened.Draft.AuthorId, isNew: false))
            {
                return Results.Redirect("/admin");
            }

            var back = "/admin/edit?path=" + Uri.EscapeDataString(item.SourcePath);
            if (!await Confirmation.IsConfirmedAsync(context))
            {
                return Confirmation.Refused(back);
            }

            if (!await editor.DiscardChangesAsync(item.SourcePath, etag, context.RequestAborted))
            {
                return Results.Redirect(back + "&changes=unchanged");
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), AuditActions.ChangesDiscarded, item.SourcePath), CancellationToken.None);
            return Results.Redirect(back + "&changes=discarded");
        });
}
