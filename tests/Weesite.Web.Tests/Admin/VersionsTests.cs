using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content.Sources;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>The page of every earlier version (T-0108), and the editor's unsaved marker (T-0109).</summary>
internal sealed class VersionsTests
{
    private const string Post = "/admin/edit?path=posts%2Fhello-world.md";

    [Test]
    public async Task The_editor_shows_five_versions_and_links_to_a_page_with_all_of_them()
    {
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 7);
        using var admin = Client(factory, EditorRole.Admin);

        var editor = await admin.GetStringAsync(new Uri(Post, UriKind.Relative));
        var page = await admin.GetStringAsync(new Uri("/admin/versions?path=posts%2Fhello-world.md", UriKind.Relative));

        await Assert.That(editor).Contains("<a class=\"all-versions\" href=\"/admin/versions?path=posts%2Fhello-world.md\">All 7 versions</a>");
        await Assert.That(editor).DoesNotContain("<details");
        await Assert.That(page).Contains("<h1>Versions of Hello, world</h1>");
        await Assert.That(page).Contains("Versions, newest first: 7");
        await Assert.That(Count(page, "aria-label=\"Open the version of ")).IsEqualTo(6);
        await Assert.That(page).Contains("2026-01-07 12:00:00 UTC");
        await Assert.That(page).Contains("2026-01-01 12:00:00 UTC");
    }

    [Test]
    [Arguments("/admin/versions?path=posts%2Fno-such-post.md", EditorRole.Admin, HttpStatusCode.NotFound)]
    [Arguments("/admin/versions", EditorRole.Admin, HttpStatusCode.NotFound)]
    public async Task The_versions_page_needs_an_item(string path, EditorRole role, HttpStatusCode status)
    {
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 2);
        using var client = Client(factory, role);

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));

        await Assert.That(response.StatusCode).IsEqualTo(status);
    }

    [Test]
    public async Task An_author_cant_list_the_versions_of_someone_elses_post()
    {
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 2);
        using var author = Client(factory, EditorRole.Author);

        using var response = await author.GetAsync(new Uri("/admin/versions?path=posts%2Fhello-world.md", UriKind.Relative));

        // T-0177: as for a missing post, so it says nothing of the item.
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task An_earlier_version_loaded_to_restore_is_marked_unsaved()
    {
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 2);
        using var admin = Client(factory, EditorRole.Admin);

        var opened = await admin.GetStringAsync(new Uri(Post, UriKind.Relative));
        var restoring = await admin.GetStringAsync(new Uri(Post + "&version=v1", UriKind.Relative));

        await Assert.That(opened).DoesNotContain("data-unsaved=\"true\"");
        await Assert.That(restoring).Contains("data-unsaved=\"true\"");

        // The form posts back with the version, so the save is audited as a restore (F-0077).
        await Assert.That(System.Text.RegularExpressions.Regex.Match(restoring, "<form method=\"post\" class=\"editor\"[^>]*action=\"([^\"]*)\"").Groups[1].Value)
            .IsEqualTo("/admin/edit?path=posts%2Fhello-world.md&amp;version=v1");
    }

    [Test]
    public async Task Saving_an_earlier_version_is_audited_as_a_restore()
    {
        // F-0118: the test above only checked the form's address, not the audit entry.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        // A version with other text: restoring one that says what's stored now writes nothing (F-0177).
        await using var factory = WithVersions(site, 2, listOlder: true);
        using var admin = Client(factory, EditorRole.Admin);

        var restoring = await admin.GetStringAsync(new Uri(Post + "&version=older", UriKind.Relative));
        using var saved = await EditorPageTests.Post(admin, Post + "&version=older", restoring, "save", EditorPageTests.Fields(restoring));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(1, CancellationToken.None);

        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(audit.Single().Action).IsEqualTo("item-restored");
    }

    [Test]
    public async Task The_difference_can_show_only_the_changes_and_the_lines_around_them()
    {
        // F-0126.
        using var copy = new SiteCopy();
        var file = Path.Combine(copy.Root, "content", "posts", "hello-world.md");
        await File.AppendAllTextAsync(file, "\n" + string.Join("\n\n", Enumerable.Range(1, 30).Select(i => $"Filler {i}.")) + "\n");
        await using var site = new SiteFactory(copy.Root);
        await using var factory = WithVersions(site, 2, listOlder: true);
        using var admin = Client(factory, EditorRole.Admin);

        var all = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=older", UriKind.Relative)));
        var only = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=older&changes=only", UriKind.Relative)));

        await Assert.That(all).Contains("Filler 15.");
        await Assert.That(all).DoesNotContain("unchanged lines left out");
        // U-45: the author's name beside the ID the file holds.
        await Assert.That(all).Contains("<code>author: example-author</code><span class=\"diff-note\">(Example Author)</span>");
        await Assert.That(only).DoesNotContain("Filler 15.");
        await Assert.That(only).Contains("Filler 30.");
        await Assert.That(only).Contains("A closing line, since cut.");
        await Assert.That(only).Contains("unchanged lines left out");
        await Assert.That(only).Contains("An opening line, since cut.");
        await Assert.That(only).Contains("<a href=\"/admin/diff?path=posts%2Fhello-world.md&version=older&changes=only\" aria-current=\"page\">");
    }

    [Test]
    public async Task Any_two_versions_compare_and_the_changes_before_and_after_are_a_link_away()
    {
        // F-0140, F-0141: v3 is current, v2 and v1 before it, newest first.
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 3);
        using var admin = Client(factory, EditorRole.Admin);

        var middle = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=v1&to=v2", UriKind.Relative)));
        var current = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=v2&to=v3", UriKind.Relative)));
        var oldest = System.Net.WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=v1", UriKind.Relative)));

        await Assert.That(middle).Contains("the version of 2026-01-01 12:00:00 UTC against 2026-01-02 12:00:00 UTC");
        await Assert.That(middle).Contains("<option value=\"v1\" selected>2026-01-01 12:00:00 UTC</option>");
        await Assert.That(middle).Contains("<option value=\"v2\" selected>2026-01-02 12:00:00 UTC</option>");
        await Assert.That(middle).Contains("<option value=\"\">the current text (2026-01-03 12:00:00 UTC)</option>");
        await Assert.That(middle).Contains("<a class=\"newer\" href=\"/admin/diff?path=posts%2Fhello-world.md&version=v2\" rel=\"next\">The change after");
        await Assert.That(middle).DoesNotContain("The change before");

        // The current version chosen by its ID is the current text; the change before is v1 to v2.
        await Assert.That(current).Contains("against the current text");
        await Assert.That(current).Contains("<a href=\"/admin/diff?path=posts%2Fhello-world.md&version=v1&to=v2\" rel=\"prev\">");
        await Assert.That(current).DoesNotContain("The change after");
        await Assert.That(oldest).DoesNotContain("diff-steps");
    }

    [Test]
    public async Task Pending_changes_list_their_own_saves_to_compare_and_restore()
    {
        // T-0232: while a published item's changes wait, their saves are listed beside its history.
        // It writes: a copy of the site, not the seed itself.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = WithVersions(site, 3);
        using var admin = Client(factory, EditorRole.Admin);
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Title = "Hello, pending" }, opened.ETag, 1, null, Weesite.Content.SaveMode.Pending, CancellationToken.None);

        var page = await admin.GetStringAsync(new Uri(Post, UriKind.Relative));
        var all = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/versions?path=posts%2Fhello-world.md&of=changes", UriKind.Relative)));
        var diff = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=v1&of=changes", UriKind.Relative)));
        var restore = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md&version=v1&of=changes", UriKind.Relative)));

        await Assert.That(page).Contains(">Unpublished saves</h2>");
        // F-0331: the header said when the public version was saved, not the changes.
        await Assert.That(page).Contains("<span class=\"saved\">changes saved 2026-02-03");
        await Assert.That(page).DoesNotContain("<span class=\"saved\">saved 2026-01-03");
        await Assert.That(page).Contains("href=\"/admin/diff?path=posts%2Fhello-world.md&amp;version=v1&amp;of=changes\"");
        await Assert.That(page).Contains("href=\"/admin/edit?path=posts%2Fhello-world.md&amp;version=v1&amp;of=changes\"");
        await Assert.That(all).Contains("<h1>Unpublished saves of Hello, world</h1>");
        await Assert.That(all).Contains("/admin/diff?path=posts%2Fhello-world.md&version=v1&of=changes");
        await Assert.That(diff).Contains("against the latest unpublished save");
        await Assert.That(restore).Contains("value=\"Hello, pending\"");
    }

    [Test]
    public async Task Without_pending_changes_there_are_no_unpublished_saves()
    {
        await using var site = new SiteFactory();
        await using var factory = WithVersions(site, 3);
        using var admin = Client(factory, EditorRole.Admin);

        var page = await admin.GetStringAsync(new Uri(Post, UriKind.Relative));
        using var diff = await admin.GetAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&version=v1&of=changes", UriKind.Relative));

        await Assert.That(page).DoesNotContain("Unpublished saves");
        await Assert.That(page).Contains("<span class=\"saved\">saved 2026-01-03");
        await Assert.That(diff.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(diff.Headers.Location?.PathAndQuery).IsEqualTo("/admin/edit?path=posts%2Fhello-world.md");
    }

    private static int Count(string text, string part) => (text.Length - text.Replace(part, "", StringComparison.Ordinal).Length) / part.Length;

    // The file store keeps no versions; this one reports some for every post, the newest current.
    private static WebApplicationFactory<Program> WithVersions(SiteFactory site, int count, bool listOlder = false) =>
        site.WithTestSignIn().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var existing = services.Last(d => d.ServiceType == typeof(IContentStore));
            services.Remove(existing);
            services.AddSingleton<IContentStore>(provider =>
                new Versioned((IContentStore)(existing.ImplementationInstance ?? existing.ImplementationFactory!(provider)), count, listOlder));
        }));

    private sealed class Versioned(IContentStore inner, int count, bool listOlder) : IContentStore
    {
        public Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken) => inner.ReadAsync(path, cancellationToken);

        public Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, text, ifMatch, cancellationToken);

        public Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, text, ifMatch, basedOn, cancellationToken);

        public Task<string?> BumpVersionAsync(CancellationToken cancellationToken) => inner.BumpVersionAsync(cancellationToken);

        public Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Revision>>([.. Enumerable.Range(1, count).Reverse()
                // A pending copy's saves are a month later than its item's, so the two can be told apart.
                .Select(i => new Revision($"v{i}", new DateTimeOffset(2026, Weesite.Content.ContentPaths.IsPending(path) ? 2 : 1, i, 12, 0, 0, TimeSpan.Zero), i == count)),
                // The editor opens only listed versions (T-0122): "older", when a test uses it, is the oldest.
                .. listOlder ? [new Revision("older", new DateTimeOffset(2025, 12, 1, 12, 0, 0, TimeSpan.Zero), false)] : Array.Empty<Revision>()]);

        // Version "older" has an extra line at the very start of the text and none at the end, so a
        // diff of it has changes far apart.
        public async Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken) =>
            (await inner.ReadAsync(path, cancellationToken))?.Text is { } text && versionId == "older"
                ? text.Replace("\n---\n", "\n---\nAn opening line, since cut.\n", StringComparison.Ordinal) + "\nA closing line, since cut.\n"
                : (await inner.ReadAsync(path, cancellationToken))?.Text;

        public Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken) => inner.DeleteAsync(path, ifMatch, cancellationToken);

        public Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken) => inner.ReadSettingsFileAsync(name, cancellationToken);

        public Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken) =>
            inner.WriteSettingsFileAsync(name, text, ifMatch, cancellationToken);
    }
}
