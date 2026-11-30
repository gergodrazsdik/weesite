using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Tests;

/// <summary>Connected apps on Your profile and Editors (ADR 0007, T-0082).</summary>
internal sealed partial class ConnectedAppsTests
{
    [Test]
    public async Task Your_profile_lists_your_apps_and_revokes_one()
    {
        await using var site = new OAuthSite();
        using var browser = site.Client();
        var clientId = await site.RegisterAsync("http://127.0.0.1:5555/callback", "Claude Code");
        var tokens = await OAuthSite.GrantAsync(browser, clientId);

        var profile = await browser.GetStringAsync(new Uri("/admin/profile", UriKind.Relative));
        await Assert.That(profile).Contains("<th scope=\"row\">Claude Code<span class=\"muted app-source\">");
        await Assert.That(profile).Contains("Drafts only");

        using var revoked = await PostRevokeAsync(browser, profile, GrantId(profile));
        await Assert.That(revoked.Headers.Location!.OriginalString).IsEqualTo("/admin/profile?apps=revoked#connected-apps");
        await Assert.That(await site.Tokens.ValidateAsync(tokens.GetProperty("access_token").GetString(), "http://localhost/mcp/editor", CancellationToken.None)).IsNull();
        var after = await browser.GetStringAsync(new Uri("/admin/profile?apps=revoked", UriKind.Relative));
        await Assert.That(after).Contains("No apps are connected.");
        await Assert.That(after).Contains("The app&#x27;s access is revoked.");
    }

    [Test]
    public async Task Two_grants_of_one_app_are_revoked_by_when_they_were_connected()
    {
        // F-0334: "Revoke Claude" twice told a screen reader user nothing about which.
        await using var site = new OAuthSite();
        var store = site.Services.GetRequiredService<IOAuthStore>();
        var first = new DateTimeOffset(2026, 11, 20, 10, 11, 12, TimeSpan.Zero);
        var second = new DateTimeOffset(2026, 11, 28, 9, 0, 5, TimeSpan.Zero);
        foreach (var (id, at) in new[] { ("older123", first), ("newer123", second) })
        {
            await store.AddGrantAsync(new OAuthGrant(id, "editor@example.com", "https://claude.ai/oauth/claude-code-client-metadata", "Claude", "http://localhost/mcp/editor", at, at, "h", null, DateTimeOffset.UtcNow.AddDays(30)), CancellationToken.None);
        }

        using var browser = site.Client();
        var profile = WebUtility.HtmlDecode(await browser.GetStringAsync(new Uri("/admin/profile", UriKind.Relative)));

        await Assert.That(profile).Contains("aria-label=\"Revoke Claude (from claude.ai), connected 2026-11-20 10:11:12 UTC\"");
        await Assert.That(profile).Contains("aria-label=\"Revoke Claude (from claude.ai), connected 2026-11-28 09:00:05 UTC\"");
        await Assert.That(profile).Contains("data-confirm-title=\"Revoke Claude (from claude.ai), connected 2026-11-28 09:00:05 UTC?\"");
    }

    [Test]
    public async Task An_author_cannot_revoke_someone_else_s_app()
    {
        await using var site = new OAuthSite(role: EditorRole.Author);
        var store = site.Services.GetRequiredService<IOAuthStore>();
        var now = DateTimeOffset.UtcNow;
        await store.AddGrantAsync(new OAuthGrant("theirs123", "boss@example.com", "c", "Their app", "http://localhost/mcp/editor", now, now, "h", null, now.AddDays(30)), CancellationToken.None);
        using var author = site.Client(EditorRole.Author);

        var profile = await author.GetStringAsync(new Uri("/admin/profile", UriKind.Relative));
        using var refused = await PostRevokeAsync(author, profile, "theirs123");

        await Assert.That(profile).DoesNotContain("Their app");
        await Assert.That(refused.Headers.Location!.OriginalString).IsEqualTo("/admin/profile?apps=missing#connected-apps");
        await Assert.That(await store.FindGrantAsync("theirs123", CancellationToken.None)).IsNotNull();
    }

    [Test]
    public async Task Editors_lists_everyone_s_apps_and_removing_an_editor_revokes_theirs()
    {
        await using var site = new OAuthSite();
        var store = site.Services.GetRequiredService<IOAuthStore>();
        await site.Services.GetRequiredService<IEditorStore>().SetAsync(new Editor("writer@example.com", EditorRole.Author, "test", DateTimeOffset.UtcNow), CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        await store.AddGrantAsync(new OAuthGrant("writer123", "writer@example.com", "c", "Writer's app", "http://localhost/mcp/editor", now, now, "h", null, now.AddDays(30), Access: Weesite.Web.Agents.OAuth.AppAccess.Publish), CancellationToken.None);
        using var admin = site.Client();

        var editors = await admin.GetStringAsync(new Uri("/admin/editors", UriKind.Relative));
        await Assert.That(editors).Contains("Writer&#x27;s app");
        await Assert.That(editors).Contains("<td class=\"email\">writer@example.com</td>");

        // T-0123: each row's Save says whose role it saves.
        await Assert.That(editors).Contains("aria-label=\"Save the role of writer@example.com\"");
        await Assert.That(editors).Contains("Drafts, edits and publishing");

        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", Forms.Token().Match(editors).Groups[1].Value), new("email", "writer@example.com"), new(Confirmation.Field, "1")]);
        using var removed = await admin.PostAsync(new Uri("/admin/editors/remove", UriKind.Relative), form);

        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(await store.FindGrantAsync("writer123", CancellationToken.None)).IsNull();
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);
        await Assert.That(audit.Any(e => e.Action == "oauth-revoke" && e.Actor == "editor@example.com" && e.Target == "Writer's app (writer@example.com)")).IsTrue();

        // Their sessions end too, and stay ended if they're added again.
        await Assert.That(await site.Services.GetRequiredService<IEditorStore>().FindSessionsEndedAsync("writer@example.com", CancellationToken.None)).IsNotNull();
    }

    [Test]
    public async Task Sign_out_everywhere_ends_every_session_and_is_audited()
    {
        await using var site = new OAuthSite();
        using var browser = site.Client();
        var profile = await browser.GetStringAsync(new Uri("/admin/profile", UriKind.Relative));
        await Assert.That(profile).Contains("action=\"/admin/sign-out-everywhere\"");

        using var form = new FormUrlEncodedContent([new("__RequestVerificationToken", Forms.Token().Match(profile).Groups[1].Value), new(Confirmation.Field, "1")]);
        using var response = await browser.PostAsync(new Uri("/admin/sign-out-everywhere", UriKind.Relative), form);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(response.Headers.Location!.OriginalString).IsEqualTo("/");
        await Assert.That(await site.Services.GetRequiredService<IEditorStore>().FindSessionsEndedAsync("editor@example.com", CancellationToken.None)).IsNotNull();
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);
        await Assert.That(audit.Any(e => e.Action == "sign-out-everywhere" && e.Actor == "editor@example.com")).IsTrue();
    }

    [Test]
    public async Task Sign_out_everywhere_needs_the_antiforgery_token()
    {
        await using var site = new OAuthSite();
        using var browser = site.Client();

        using var form = new FormUrlEncodedContent([]);
        using var response = await browser.PostAsync(new Uri("/admin/sign-out-everywhere", UriKind.Relative), form);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await site.Services.GetRequiredService<IEditorStore>().FindSessionsEndedAsync("editor@example.com", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task Revoking_removing_and_signing_out_everywhere_need_the_confirm_dialog_s_field()
    {
        // Without JavaScript the dialog never asks, so the post comes without its field: nothing
        // changes, and the page says why (U-67).
        await using var site = new OAuthSite();
        var store = site.Services.GetRequiredService<IOAuthStore>();
        var now = DateTimeOffset.UtcNow;
        await store.AddGrantAsync(new OAuthGrant("writer123", "writer@example.com", "c", "Writer's app", "http://localhost/mcp/editor", now, now, "h", null, now.AddDays(30)), CancellationToken.None);
        using var admin = site.Client();
        var editors = await admin.GetStringAsync(new Uri("/admin/editors", UriKind.Relative));
        var profile = await admin.GetStringAsync(new Uri("/admin/profile", UriKind.Relative));
        var token = Forms.Token().Match(profile).Groups[1].Value;

        using var revoke = await PostRevokeAsync(admin, editors, "writer123", "editors", confirmed: false);
        using var removeForm = new FormUrlEncodedContent([new("__RequestVerificationToken", Forms.Token().Match(editors).Groups[1].Value), new("email", "writer@example.com")]);
        using var remove = await admin.PostAsync(new Uri("/admin/editors/remove", UriKind.Relative), removeForm);
        using var signOutForm = new FormUrlEncodedContent([new("__RequestVerificationToken", token)]);
        using var signOut = await admin.PostAsync(new Uri("/admin/sign-out-everywhere", UriKind.Relative), signOutForm);
        var after = await admin.GetStringAsync(new Uri(signOut.Headers.Location!.OriginalString, UriKind.Relative));

        await Assert.That(revoke.Headers.Location!.OriginalString).IsEqualTo("/admin/editors?unconfirmed=1");
        await Assert.That(remove.Headers.Location!.OriginalString).IsEqualTo("/admin/editors?unconfirmed=1");
        await Assert.That(signOut.Headers.Location!.OriginalString).IsEqualTo("/admin/profile?unconfirmed=1");
        await Assert.That(await store.FindGrantAsync("writer123", CancellationToken.None)).IsNotNull();
        await Assert.That(await site.Services.GetRequiredService<IEditorStore>().FindSessionsEndedAsync("writer@example.com", CancellationToken.None)).IsNull();
        await Assert.That(await site.Services.GetRequiredService<IEditorStore>().FindSessionsEndedAsync("editor@example.com", CancellationToken.None)).IsNull();
        await Assert.That(after).Contains("Nothing changed: this asks you first");
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);
        await Assert.That(audit.Select(e => e.Action)).DoesNotContain("oauth-revoke").And.DoesNotContain("sign-out-everywhere");

        using var revoked = await PostRevokeAsync(admin, editors, "writer123", "editors");
        await Assert.That(revoked.Headers.Location!.OriginalString).IsEqualTo("/admin/editors?apps=revoked#connected-apps");
        await Assert.That(await store.FindGrantAsync("writer123", CancellationToken.None)).IsNull();
    }

    // Confirmed, as the dialog does (U-67), unless asked not to be.
    private static async Task<HttpResponseMessage> PostRevokeAsync(HttpClient client, string page, string grant, string returnTo = "profile", bool confirmed = true)
    {
        using var form = new FormUrlEncodedContent([
            new("__RequestVerificationToken", Forms.Token().Match(page).Groups[1].Value),
            new("grant", grant),
            new("returnTo", returnTo),
            new(Confirmation.Field, confirmed ? "1" : ""),
        ]);
        return await client.PostAsync(new Uri("/admin/connected-apps/revoke", UriKind.Relative), form);
    }

    private static string GrantId(string page) => GrantField().Match(page).Groups[1].Value;

    [GeneratedRegex("name=\"grant\" value=\"([^\"]+)\"", RegexOptions.NonBacktracking)]
    private static partial Regex GrantField();
}
