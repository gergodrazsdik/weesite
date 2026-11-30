using System.Globalization;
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
    // The longest typed time a failed schedule leads back with: "2026-11-10T09:00:00" is 19.
    private const int TypedLength = 40;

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

    /// <summary>
    /// Maps <c>POST /admin/edit/schedule</c> (T-0235): a published item's pending changes go public
    /// at a time, written as the publish time is (in the site's time zone), or, with
    /// <c>action=clear</c>, wait for someone to publish them again. Antiforgery-checked, rights like
    /// editing, at the pending copy's ETag; audited.
    /// </summary>
    /// <param name="app">The admin group.</param>
    public static void MapScheduleChanges(IEndpointRouteBuilder app) =>
        app.MapPost("/edit/schedule", async (
            [FromForm] string path,
            [FromForm] string etag,
            [FromForm] string? at,
            [FromForm] string? action,
            HttpContext context,
            ContentEditor editor,
            ContentCatalogProvider content,
            IAuditLog audit,
            TimeProvider time) =>
        {
            if (content.Current.AllItems.FirstOrDefault(i => i.SourcePath == path) is not { } item
                || await editor.OpenAsync(item.SourcePath, context.RequestAborted) is not { } opened
                || !EditorRights.CanEdit(context.User, opened.Draft.Kind, opened.Draft.AuthorId, isNew: false))
            {
                return Results.Redirect("/admin");
            }

            var back = "/admin/edit?path=" + Uri.EscapeDataString(item.SourcePath);
            // An error leads back with the time as typed, so the field shows it to correct (F-0332):
            // encoded, and no longer than any time the field takes.
            var typed = at?.Trim() is { Length: > 0 } text ? "&at=" + Uri.EscapeDataString(text.Length > TypedLength ? text[..TypedLength] : text) : "";
            IResult Failed(string result) => Results.Redirect(back + "&changes=" + result + typed);

            // Scheduled and due, the item is public, but only published changes can be scheduled:
            // the scheduled publishing saves it as published within a minute (F-0327).
            if (opened.Draft is { Status: ContentStatus.Scheduled, PublishAt: { } due } && due <= time.GetUtcNow())
            {
                return Failed("schedule-due");
            }

            DateTimeOffset? when = null;
            if (action != "clear")
            {
                if (!DateTime.TryParseExact(at?.Trim(), ["yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
                    || SiteTime.FromLocal(local, content.Current.Site.Zone) is not { } parsed)
                {
                    return Failed("schedule-unreadable");
                }

                when = parsed;
            }

            switch (await editor.ScheduleChangesAsync(item.SourcePath, etag, when, context.RequestAborted))
            {
                case ContentSaved { Unchanged: true }:
                    return Results.Redirect(back);
                case ContentSaved:
                    await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), when is null ? AuditActions.ChangesUnscheduled : AuditActions.ChangesScheduled, item.SourcePath), CancellationToken.None);
                    return Results.Redirect(back + (when is null ? "&changes=unscheduled" : "&changes=scheduled"));
                case ContentInvalid { Field: ContentField.PublishAt }:
                    return Failed("schedule-past");
                case ContentInvalid:
                case ContentConflict:
                    return Failed("schedule-changed");
                default:
                    throw new System.Diagnostics.UnreachableException();
            }
        });
}
