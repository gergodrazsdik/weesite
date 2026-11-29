using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Net.Http.Headers;
using Weesite.Content;
using Weesite.Web.Agents.OAuth;
using Weesite.Web.Analytics;

namespace Weesite.Web.Admin;

/// <summary>
/// The sign-in and sign-out posts, and the headers every <c>/admin</c> response gets: no
/// indexing, no caching.
/// </summary>
internal static class AdminEndpoints
{
    /// <summary>
    /// Adds what the admin needs beyond sign-in (T-0212): the editors and the audit log, the
    /// invitations, media replacement, the backup import's staging, the import and the factory reset.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="inMemory">Whether they're kept in memory (content from files) rather than in Table and Blob Storage.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddAdmin(this IServiceCollection services, bool inMemory)
    {
        if (inMemory)
        {
            services.AddSingleton<IEditorStore, MemoryEditorStore>();
            services.AddSingleton<IAuditLog, MemoryAuditLog>();
            services.AddSingleton<IImportStaging, MemoryImportStaging>();
        }
        else
        {
            services.AddSingleton<IEditorStore, TableEditorStore>();
            services.AddSingleton<IAuditLog, TableAuditLog>();
            services.AddSingleton<IImportStaging, BlobImportStaging>();
        }

        services.AddSingleton<EditorInvitations>();
        services.AddSingleton<MediaReplacer>();
        services.AddSingleton<MediaCount>();

        // Importing a backup zip (T-0051), and the factory reset (T-0100).
        services.AddSingleton<SiteImport>();
        services.AddSingleton<ResetStores>();
        services.AddSingleton<SiteReset>();
        services.AddSingleton<RenderGate>();
        return services;
    }

    /// <summary>
    /// Maps every <c>/admin</c> endpoint in one group that requires an editor's sign-in (T-0203,
    /// F-0277), so a new endpoint is protected unless it says otherwise: signing in and out do,
    /// and admin-only ones add <see cref="EditorClaims.AdminPolicy"/>. The pages are Razor
    /// components with their own <c>[Authorize]</c>; <c>AdminAuthorizationTests</c> checks both.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapAdmin(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/admin").RequireAuthorization(EditorClaims.EditorPolicy);
        admin.MapAdminSignIn();
        admin.MapConnectedApps();
        MessageEndpoints.MapMessages(admin);
        CommentModeration.MapCommentModeration(admin);
        admin.MapEditorManagement();
        admin.MapEditorPreview();
        admin.MapEditorState();
        admin.MapExport();
        admin.MapExportBundle();
        admin.MapBackup();
        SiteImport.MapImport(admin);
        admin.MapReindex();
        SiteReset.MapSiteReset(admin);
        Deletion.MapDeletion(admin);
        PendingChangesEndpoints.MapPendingChanges(admin);
        PendingChangesEndpoints.MapScheduleChanges(admin);
        admin.MapMediaAdmin();
        admin.MapAuditExport();
        admin.MapPostReport();
        admin.MapAnalyticsReport();
    }

    /// <summary>
    /// Marks <c>/admin</c> responses as private and not for search engines, and answers 403 to a
    /// request the browser makes for something a page embeds, such as an image (T-0177): only pages,
    /// the admin's own scripts and stylesheets, its scripts' requests and downloads load from
    /// <c>/admin</c>, so text on a page can't make an editor's browser call an admin address.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void UseAdminHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";

                // The admin's scripts (wwwroot/admin/) are static files at fingerprinted addresses,
                // public like the rest: their own year-long caching stands. With no-store beside it,
                // every admin page downloaded them again (F-0281).
                if (context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.StaticAssets.StaticAssetDescriptor>() is null)
                {
                    context.Response.Headers[HeaderNames.CacheControl] = "no-store";
                }
                if (!IsAllowedDestination(context.Request.Headers["Sec-Fetch-Dest"]))
                {
                    context.Features.Get<Microsoft.AspNetCore.Diagnostics.IStatusCodePagesFeature>()?.Enabled = false;
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return;
                }
            }

            await next(context);
        });

    /// <summary>
    /// Gets whether a request's <c>Sec-Fetch-Dest</c> may load from <c>/admin</c>: a page
    /// (<c>document</c>), a script's request or a download (<c>empty</c>), the admin's scripts and
    /// stylesheets, or none given (a browser without Fetch Metadata, or not a browser).
    /// </summary>
    /// <param name="destination">The header's value.</param>
    /// <returns>True when the request may go on.</returns>
    internal static bool IsAllowedDestination(string? destination) =>
        destination is null or "" or "document" or "empty" or "script" or "style";

    /// <summary>
    /// Maps <c>POST /admin/sign-in</c>, <c>POST /admin/sign-out</c> and
    /// <c>POST /admin/sign-out-everywhere</c> (antiforgery-checked forms).
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapAdminSignIn(this IEndpointRouteBuilder app)
    {
        app.MapPost("/sign-in", ([FromForm] string provider, [FromForm] string? returnUrl, IConfiguration configuration) =>
            SignIn.ConfiguredProviders(configuration).Contains(provider)
                ? Results.Challenge(new AuthenticationProperties { RedirectUri = LocalUrl(returnUrl) }, [provider])
                : Results.Redirect("/admin/sign-in"))
            .WithMetadata(new RequireAntiforgeryTokenAttribute())
            .AllowAnonymous();

        // No form fields to bind, so the token is checked here rather than by binding.
        app.MapPost("/sign-out", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            if (context.User.FindFirst(ClaimTypes.Email)?.Value is { } email)
            {
                var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow();
                await context.RequestServices.GetRequiredService<IAuditLog>().WriteAsync(new AuditEntry(now, email, AuditActions.SignOut), context.RequestAborted);
            }

            await context.SignOutAsync(EditorClaims.Scheme);
            return Results.Redirect("/");
        }).DisableAntiforgery().AllowAnonymous();

        // Your profile: ends every sign-in of this editor, in every browser, this one included.
        // Other replicas notice within SignIn.RoleRecheck. Connected apps stay; they're revoked apart.
        app.MapPost("/sign-out-everywhere", async (HttpContext context, IAntiforgery antiforgery, IEditorStore store, IAuditLog audit, IMemoryCache cache, TimeProvider time) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            if (!await Confirmation.IsConfirmedAsync(context))
            {
                return Confirmation.Refused("/admin/profile");
            }

            var email = EditorClaims.Email(context.User);
            var now = time.GetUtcNow();
            await store.EndSessionsAsync(email, now, context.RequestAborted);
            await audit.WriteAsync(new AuditEntry(now, email, AuditActions.SignOutEverywhere), CancellationToken.None);
            cache.Remove(SignIn.RoleCacheKey(email));
            await context.SignOutAsync(EditorClaims.Scheme);
            return Results.Redirect("/");
        }).DisableAntiforgery();
    }

    /// <summary>
    /// Maps <c>POST /admin/preview</c>: Markdown in, the HTML the public site would render out, for
    /// the editor's live preview (editors only, antiforgery-checked).
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapEditorPreview(this IEndpointRouteBuilder app) =>
        app.MapPost("/preview", async ([FromForm] string? markdown, HttpContext context, Weesite.Content.Markdown.MarkdownRenderer renderer, Weesite.Content.ContentCatalogProvider content, RenderGate gate) =>
        {
            // Text over the limit isn't rendered: it couldn't be saved, and it could take minutes (T-0122).
            if ((markdown?.Length ?? 0) > ContentDraft.MaxBodyLength)
            {
                return Results.Text($"Too long to preview: the text can be at most {ContentDraft.MaxBodyLength:N0} characters.", statusCode: StatusCodes.Status413PayloadTooLarge);
            }

            // One at a time per editor (T-0177); the preview says so and catches up at the next pause.
            using var turn = await gate.EnterAsync(context.User, RenderGate.PreviewWait, context.RequestAborted);
            if (turn is null)
            {
                return Results.Text("Another preview of yours is still being made.", statusCode: StatusCodes.Status429TooManyRequests);
            }

            // The words as the site counts them, for the editor's reading time (F-0181).
            var rendered = renderer.Render(markdown ?? "", content.Current.Media, sourceLines: true);
            context.Response.Headers[PreviewWordsHeader] = rendered.Words.ToString(CultureInfo.InvariantCulture);
            return Results.Content(rendered.Html, "text/html; charset=utf-8");
        });

    /// <summary>The preview's response header with the text's word count.</summary>
    internal const string PreviewWordsHeader = "Weesite-Words";

    /// <summary>
    /// Maps <c>GET /admin/edit/state?path=…</c>: the stored version of an item the editor may change,
    /// so the edit page can tell when someone else saved it meanwhile, in another tab, in /admin or
    /// through an app (T-0141): its pending changes' version when it has some (ADR 0013). 404 once it's deleted, and for an item the editor may not change (T-0177); never cached.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapEditorState(this IEndpointRouteBuilder app) =>
        app.MapGet("/edit/state", async (string? path, HttpContext context, ContentEditor editor) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            // A missing item and one the editor may not change get the same answer (T-0177). The
            // version the editor works on: a public item's pending changes when it has some (ADR 0013).
            var opened = string.IsNullOrEmpty(path) ? null : await editor.OpenForEditingAsync(path, context.RequestAborted);
            return opened is not null && EditorRights.CanEdit(context.User, opened.Draft.Kind, opened.Draft.AuthorId, isNew: false)
                ? Results.Json(new { etag = opened.ETag })
                : Results.NotFound();
        });

    /// <summary>
    /// Maps the editors page's posts (admins only, antiforgery-checked): add an editor or change
    /// their role, and remove one. Each redirects back with a status. Nobody can change their own
    /// entry or a configured admin, so nobody can lock the site out.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void MapEditorManagement(this IEndpointRouteBuilder app)
    {
        app.MapPost("/editors", async ([FromForm] string email, [FromForm] string role, HttpContext context, EditorChanges changes, EditorInvitations invitations) =>
        {
            var change = await changes.SetAsync(context.User, email, role, context.RequestAborted);

            // The invitation (ADR 0010), once the editor is saved; without email, nothing is said about it.
            var invite = change is EditorOutcome.Saved saved ? await invitations.SendAsync(context.Request, saved.Editor, saved.RoleChanged, context.RequestAborted) : null;
            return Results.Redirect(QueryUrl.With("/admin/editors", ("status", change.Status), ("invite", invite?.Status)));
        })
            .RequireAuthorization(EditorClaims.AdminPolicy);

        app.MapPost("/editors/remove", async ([FromForm] string email, HttpContext context, EditorChanges changes) =>
            await Confirmation.IsConfirmedAsync(context)
                ? Results.Redirect($"/admin/editors?status={(await changes.RemoveAsync(context.User, email, context.RequestAborted)).Status}")
                : Confirmation.Refused("/admin/editors"))
            .RequireAuthorization(EditorClaims.AdminPolicy);
    }

    /// <summary>Keeps a return URL on this site: a local path, or <c>/admin</c>.</summary>
    /// <param name="returnUrl">The requested return URL.</param>
    /// <returns>A safe local path.</returns>
    // Control characters too: browsers drop a tab or a line break from an address, so "/\t/host"
    // would become "//host", another site (T-0122).
    internal static string LocalUrl(string? returnUrl) =>
        returnUrl is { Length: > 0 } url && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
            && !url.Any(char.IsControl)
            ? url
            : "/admin";
}
