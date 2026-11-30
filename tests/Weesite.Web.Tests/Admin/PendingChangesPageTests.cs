using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// A published item's pending changes in the admin (ADR 0013, T-0201): Save keeps them beside the
/// public copy, Save and publish puts them on the site, and the edit page, the lists, the preview
/// and the comparison show them; discarding asks first.
/// </summary>
internal sealed class PendingChangesPageTests
{
    private const string Hello = "/admin/edit?path=posts%2Fhello-world.md";

    [Test]
    public async Task Save_keeps_a_published_posts_changes_and_the_admin_shows_them()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var saved = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        var edit = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        var list = await admin.GetStringAsync(new Uri("/admin/posts?status=changes", UriKind.Relative));
        using var visitor = factory.CreateClient();
        var publicPage = await visitor.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));
        var preview = await admin.GetStringAsync(new Uri("/admin/preview/post/hello-world?changes=1", UriKind.Relative));
        var compare = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/diff?path=posts%2Fhello-world.md&pending=1", UriKind.Relative)));

        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(edit).Contains("Saved. The changes aren&#x27;t public yet");
        await Assert.That(edit).Contains("These changes aren&#x27;t public yet");
        await Assert.That(edit).Contains("value=\"Hello, pending\"");
        await Assert.That(edit).Contains(">Save and publish</button>");
        await Assert.That(edit).Contains("form=\"discard-changes\"");
        await Assert.That(list).Contains("Hello, world");
        await Assert.That(list).Contains("changes pending");
        await Assert.That(publicPage).DoesNotContain("Hello, pending");
        await Assert.That(preview).Contains("Hello, pending");
        await Assert.That(preview).Contains("Preview of changes that aren");
        await Assert.That(compare).Contains("the published version against the changes not public yet");
        await Assert.That(compare).Contains("title: Hello, pending");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsTrue();
    }

    [Test]
    public async Task Save_and_publish_puts_the_changes_on_the_site()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var published = await EditorPageTests.Post(admin, "/admin/edit", page, "publish", EditorPageTests.Fields(page));
        var edit = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var visitor = factory.CreateClient();
        var publicPage = await visitor.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));

        await Assert.That(published.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(edit).Contains("Saved and published.");
        await Assert.That(edit).DoesNotContain("These changes aren&#x27;t public yet");
        await Assert.That(publicPage).Contains("Hello, pending");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsFalse();
    }

    [Test]
    public async Task Discarding_asks_first_and_keeps_the_published_version()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        var etag = DiscardETag(page);

        // Without the dialog's answer nothing changes (U-67).
        using var unconfirmed = await PostFormAsync(admin, "/admin/edit/discard", page, ("path", "posts/hello-world.md"), ("etag", etag));
        using var discarded = await PostFormAsync(admin, "/admin/edit/discard", page, ("path", "posts/hello-world.md"), ("etag", etag), ("confirmed", "1"));
        var edit = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(discarded.Headers.Location!.OriginalString, UriKind.Relative)));
        using var again = await PostFormAsync(admin, "/admin/edit/discard", page, ("path", "posts/hello-world.md"), ("etag", etag), ("confirmed", "1"));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        await Assert.That(unconfirmed.Headers.Location?.OriginalString).IsEqualTo(Hello + "&unconfirmed=1");
        await Assert.That(discarded.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=discarded");
        await Assert.That(edit).Contains("Changes discarded: the editor shows the published version.");
        await Assert.That(edit).Contains("value=\"Hello, world\"");
        await Assert.That(again.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=unchanged");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsFalse();
        await Assert.That(audit.Select(e => e.Action)).IsEquivalentTo(["changes-discarded", "changes-saved"]);
    }

    [Test]
    public async Task A_fix_published_meanwhile_is_compared_before_publishing_anyway()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        var changes = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));

        // Meanwhile, a fix to the public copy, as replacing an image makes.
        var editor = factory.Services.GetRequiredService<ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Body = opened.Draft.Body + "\n\nA fix." }, opened.ETag, CancellationToken.None);

        using var refused = await EditorPageTests.Post(admin, "/admin/edit", changes, "publish", EditorPageTests.Fields(changes));
        var conflict = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        using var anyway = await EditorPageTests.Post(admin, "/admin/edit", conflict, "publish-anyway", EditorPageTests.Fields(conflict));
        using var visitor = factory.CreateClient();
        var publicPage = await visitor.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));

        await Assert.That(conflict).Contains("The published version changed since these changes were started");
        await Assert.That(conflict).Contains("value=\"publish-anyway\"");
        await Assert.That(conflict).Contains("Compare with the published version");
        await Assert.That(anyway.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(publicPage).Contains("Hello, pending");
    }

    [Test]
    public async Task The_stored_version_the_edit_page_checks_is_that_of_the_pending_copy()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        var edit = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var state = JsonDocument.Parse(await admin.GetStringAsync(new Uri("/admin/edit/state?path=posts%2Fhello-world.md", UriKind.Relative)));

        await Assert.That(state.RootElement.GetProperty("etag").GetString()).IsEqualTo(DiscardETag(edit));
    }

    [Test]
    public async Task Drafts_save_as_before_with_one_save_button()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var blank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var created = await EditorPageTests.Post(admin, "/admin/new/post", blank, "save", ("Title", "A draft"), ("Slug", "a-draft"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));
        var edit = await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fa-draft.md", UriKind.Relative));

        await Assert.That(edit).DoesNotContain("Save and publish");
        await Assert.That(edit).DoesNotContain("These changes aren&#x27;t public yet");
        await Assert.That(Directory.Exists(Path.Combine(copy.Root, "content", "pending"))).IsFalse();
    }

    [Test]
    public async Task Changes_are_scheduled_shown_with_their_time_and_the_time_taken_off()
    {
        // T-0235: in the site's time zone, as the publish time is written.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        var etag = DiscardETag(page);
        var zone = factory.Services.GetRequiredService<ContentCatalogProvider>().Current.Site.Zone;
        var when = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow.AddDays(1), zone).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        using var unreadable = await PostFormAsync(admin, "/admin/edit/schedule", page, ("path", "posts/hello-world.md"), ("etag", etag), ("at", "tomorrow"), ("action", "schedule"));
        using var past = await PostFormAsync(admin, "/admin/edit/schedule", page, ("path", "posts/hello-world.md"), ("etag", etag), ("at", "2026-01-01 08:00"), ("action", "schedule"));
        using var scheduled = await PostFormAsync(admin, "/admin/edit/schedule", page, ("path", "posts/hello-world.md"), ("etag", etag), ("at", when), ("action", "schedule"));
        var edit = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(scheduled.Headers.Location!.OriginalString, UriKind.Relative)));
        var list = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/posts?status=changes", UriKind.Relative)));
        using var cleared = await PostFormAsync(admin, "/admin/edit/schedule", edit, ("path", "posts/hello-world.md"), ("etag", DiscardETag(edit)), ("action", "clear"));
        var after = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(cleared.Headers.Location!.OriginalString, UriKind.Relative)));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        await Assert.That(unreadable.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=schedule-unreadable&at=tomorrow");
        await Assert.That(past.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=schedule-past&at=2026-01-01%2008%3A00");
        await Assert.That(scheduled.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=scheduled");
        await Assert.That(edit).Contains("Scheduled: the changes go public at");
        await Assert.That(edit).Contains("They go public at");
        await Assert.That(edit).Contains(">Take the time off</button>");
        await Assert.That(list).Contains("changes at ");
        await Assert.That(after).Contains("The time is off: the changes wait for you to publish them.");
        await Assert.That(after).Contains("id=\"changes-at\"");
        await Assert.That(audit.Select(e => e.Action)).Contains("changes-scheduled").And.Contains("changes-unscheduled");
    }

    [Test]
    [Arguments("save")]
    [Arguments("publish")]
    public async Task Saving_the_published_text_back_says_the_changes_were_discarded(string action)
    {
        // F-0320: not "Saved and published", and audited as discarded, not as published.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));

        using var undone = await EditorPageTests.Post(admin, "/admin/edit", page, action, [.. EditorPageTests.Fields(page), ("Title", "Hello, world")]);
        var edit = WebUtility.HtmlDecode(await admin.GetStringAsync(undone.Headers.Location));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        await Assert.That(undone.Headers.Location?.OriginalString).EndsWith(Hello + "&changes=dropped");
        await Assert.That(edit).Contains("the changes were discarded");
        await Assert.That(edit).DoesNotContain("Saved and published.");
        await Assert.That(edit).DoesNotContain("These changes aren't public yet");
        await Assert.That(audit.Select(e => e.Action)).Contains("changes-discarded").And.DoesNotContain("changes-published");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).IsFalse();
    }

    [Test]
    public async Task Scheduling_changes_on_an_item_due_but_not_saved_as_published_says_so()
    {
        // F-0327: the item's own time has come; the scheduled publishing hasn't saved it as published yet.
        using var copy = new SiteCopy();
        await File.WriteAllTextAsync(Path.Combine(copy.Root, "content", "posts", "due-now.md"), "---\ntitle: Due now\nslug: due-now\ndate: 2026-01-01\nstatus: scheduled\npublish_at: 2026-01-01T08:00:00Z\n---\n\nIts time has come.\n");
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn().WithWebHostBuilder(builder => builder.UseSetting("Content:ReloadSeconds", "0"));
        using var admin = Client(factory, EditorRole.Admin);
        const string Due = "/admin/edit?path=posts%2Fdue-now.md";
        var page = await admin.GetStringAsync(new Uri(Due, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Due now, changed")]);
        page = await admin.GetStringAsync(new Uri(Due, UriKind.Relative));
        var when = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        using var scheduled = await PostFormAsync(admin, "/admin/edit/schedule", page, ("path", "posts/due-now.md"), ("etag", DiscardETag(page)), ("at", when), ("action", "schedule"));
        var edit = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(scheduled.Headers.Location!.OriginalString, UriKind.Relative)));

        await Assert.That(page).Contains("These changes aren&#x27;t public yet");
        await Assert.That(scheduled.Headers.Location?.OriginalString).IsEqualTo(Due + "&changes=schedule-due&at=" + Uri.EscapeDataString(when));
        await Assert.That(edit).Contains("the item's own publish time has just come");
        await Assert.That(edit).DoesNotContain("saved, published or discarded meanwhile");
    }

    [Test]
    public async Task A_time_that_fails_to_schedule_comes_back_to_correct_with_the_format_named()
    {
        // F-0332: the field came back empty, and the browser's "Please match the requested format"
        // named no format (the input had a pattern but no title).
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var pending = await EditorPageTests.Post(admin, "/admin/edit", page, "save", [.. EditorPageTests.Fields(page), ("Title", "Hello, pending")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));

        using var unreadable = await PostFormAsync(admin, "/admin/edit/schedule", page, ("path", "posts/hello-world.md"), ("etag", DiscardETag(page)), ("at", " 10/11/2026 \"<b>9am "), ("action", "schedule"));
        var edit = await admin.GetStringAsync(new Uri(unreadable.Headers.Location!.OriginalString, UriKind.Relative));
        var reloaded = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));

        await Assert.That(unreadable.Headers.Location?.OriginalString).IsEqualTo(Hello + "&changes=schedule-unreadable&at=10%2F11%2F2026%20%22%3Cb%3E9am");
        await Assert.That(page).Contains("title=\"A date and time such as 2026-11-10 09:00\"");
        await Assert.That(edit).Contains("value=\"10/11/2026 &quot;&lt;b&gt;9am\"");
        await Assert.That(edit).Contains("data-schedule-error");
        await Assert.That(edit).DoesNotContain("<b>9am");
        // Only with its error: the editor's own address shows the field empty.
        await Assert.That(reloaded).DoesNotContain("9am");
        await Assert.That(reloaded).DoesNotContain("data-schedule-error");
    }

    [Test]
    public async Task Publishing_a_draft_says_it_was_published()
    {
        // F-0336: Save with the status Published on a draft said only "Saved.".
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var blank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var created = await EditorPageTests.Post(admin, "/admin/new/post", blank, "save", ("Title", "A draft"), ("Slug", "a-draft"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));
        var asDraft = await admin.GetStringAsync(created.Headers.Location);
        using var published = await EditorPageTests.Post(admin, "/admin/edit", asDraft, "save", [.. EditorPageTests.Fields(asDraft), ("Status", "published")]);
        var asPublished = await admin.GetStringAsync(published.Headers.Location);

        await Assert.That(asDraft).Contains(">Saved.</span>");
        await Assert.That(asPublished).Contains(">Saved and published.</span>");
    }

    // The pending copy's ETag, as the discard form carries it.
    private static string DiscardETag(string page) =>
        System.Text.RegularExpressions.Regex.Match(page, "<input type=\"hidden\" name=\"etag\" value=\"([^\"]*)\"", System.Text.RegularExpressions.RegexOptions.NonBacktracking).Groups[1].Value;
}
