using Microsoft.AspNetCore.Mvc;
using Weesite.Web.Visitors;

namespace Weesite.Web.Admin;

/// <summary>
/// Deleting contact messages (ADR 0011): <c>POST /admin/messages/delete</c> for one,
/// <c>POST /admin/messages/delete-read</c> for every read one. Admins only, with an antiforgery
/// token (a form field binds, so it's checked) and the confirm dialog's field (<see cref="Confirmation"/>);
/// audited without the message's content.
/// </summary>
internal static class MessageEndpoints
{
    /// <summary>Maps the endpoints.</summary>
    /// <param name="app">The app.</param>
    public static void MapMessages(IEndpointRouteBuilder app)
    {
        app.MapPost("/messages/delete", async ([FromForm] string id, [FromForm] string? from, HttpContext context, IMessageStore store, IAuditLog audit, TimeProvider time) =>
        {
            // Not confirmed: back where it was asked, the message's own page when it came from there.
            if (!await Confirmation.IsConfirmedAsync(context))
            {
                return Confirmation.Refused(from == "view" && ContactMessage.ReceivedOf(id) is not null ? "/admin/messages/view?id=" + Uri.EscapeDataString(id) : "/admin/messages");
            }

            if (!await store.DeleteAsync(id, context.RequestAborted))
            {
                return Results.Redirect("/admin/messages?gone=1");
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), AuditActions.MessageDeleted, id), CancellationToken.None);
            return Results.Redirect("/admin/messages?deleted=1");
        })
        .RequireAuthorization(EditorClaims.AdminPolicy);

        app.MapPost("/messages/delete-read", async ([FromForm] string? scope, HttpContext context, IMessageStore store, IAuditLog audit, TimeProvider time) =>
        {
            if (!await Confirmation.IsConfirmedAsync(context))
            {
                return Confirmation.Refused("/admin/messages");
            }

            var count = await store.DeleteReadAsync(context.RequestAborted);
            if (count > 0)
            {
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(context.User), AuditActions.MessagesDeletedRead, count.ToString(System.Globalization.CultureInfo.InvariantCulture)), CancellationToken.None);
            }

            return Results.Redirect("/admin/messages?deletedRead=" + count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        })
        .RequireAuthorization(EditorClaims.AdminPolicy);
    }
}
