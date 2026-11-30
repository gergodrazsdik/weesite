using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>The posts list and the edit page (no JavaScript), against a copy of the sample site.</summary>
[ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
internal sealed partial class EditorPageTests(SharedSite shared)
{
    [Test]
    public async Task Admins_see_every_post_with_its_status_and_authors_only_their_own()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        using var author = Client(factory, EditorRole.Author);

        var asAdmin = await admin.GetStringAsync(new Uri("/admin/posts", UriKind.Relative));
        var asAuthor = await author.GetStringAsync(new Uri("/admin/posts", UriKind.Relative));

        await Assert.That(asAdmin).Contains("<span class=\"slug\">/blog/notes-for-a-future-post</span></th>\n                        <td><span class=\"pill draft\">Draft</span></td>");
        // U-36: a scheduled post's Date column has its date, and apart, labelled, when it goes public.
        await Assert.That(asAdmin).Contains("<span class=\"pill scheduled\">Scheduled</span>");
        await Assert.That(asAdmin).Contains("<span class=\"date-note\">goes public 2099-01-01 08:00 UTC</span>");
        await Assert.That(asAuthor).Contains("Nothing yet.");
    }

    [Test]
    public async Task The_status_help_says_draft_and_archived_take_a_public_item_off_at_once()
    {
        // F-0336: beside Published's "Save keeps your changes here", Archived didn't say that Save
        // applies it at once, and Draft had no help; a draft that isn't public needs none (F-0099).
        using var admin = Client(shared.Factory, EditorRole.Admin);

        var live = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md", UriKind.Relative)));
        var draft = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fnotes-for-a-future-post.md", UriKind.Relative)));

        await Assert.That(live).Contains("data-status=\"draft\">Save takes it off the site at once; only editors see it until it's published again.</p>");
        await Assert.That(live).Contains("data-status=\"archived\">Save takes it off the site at once: its address then answers \"removed\" (410)");
        await Assert.That(draft).DoesNotContain("data-status=\"draft\"");

        // F-0337: a public item's Scheduled (for later) takes it off at once too; a draft's goes
        // public at its time.
        await Assert.That(live).Contains("data-status=\"scheduled\">Save takes it off the site at once, until the time below; until then only editors see it.</p>");
        await Assert.That(draft).Contains("data-status=\"scheduled\">Goes public at the time below; until then only editors see it.</p>");
    }

    [Test]
    public async Task The_posts_and_pages_lists_sort_by_their_headings_and_keep_the_sort()
    {
        // U-37: links, as the posts report's, so it works without scripts; the filter, the tabs and
        // the pages keep the sort. U-38: the filter has a button.
        using var admin = Client(shared.Factory, EditorRole.Admin);

        var byDate = await admin.GetStringAsync(new Uri("/admin/posts", UriKind.Relative));
        var byTitle = await admin.GetStringAsync(new Uri("/admin/posts?sort=title&dir=asc", UriKind.Relative));
        var byTitleDown = await admin.GetStringAsync(new Uri("/admin/posts?sort=title&dir=desc&q=e", UriKind.Relative));
        var byStatus = await admin.GetStringAsync(new Uri("/admin/posts?sort=status&dir=asc", UriKind.Relative));
        var pages = await admin.GetStringAsync(new Uri("/admin/pages?sort=date", UriKind.Relative));

        var titles = Titles(byTitle);
        await Assert.That(titles).IsEquivalentTo(titles.Order(StringComparer.CurrentCulture).ToList(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var down = Titles(byTitleDown);
        await Assert.That(down).IsEquivalentTo(down.OrderDescending(StringComparer.CurrentCulture).ToList(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var dates = Regex.Matches(byDate, "<td class=\"date\">(\\d{4}-\\d{2}-\\d{2})").Select(m => m.Groups[1].Value).ToList();
        await Assert.That(dates.Count).IsGreaterThan(1);
        await Assert.That(dates).IsEquivalentTo(dates.OrderDescending(StringComparer.Ordinal).ToList(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(titles.Count).IsGreaterThan(1);

        // The default order says so on its heading, and the next press turns it round.
        await Assert.That(byDate).Matches("<th scope=\"col\" aria-sort=\"descending\">\\s*<a href=\"/admin/posts\\?sort=date&amp;dir=asc\">Date<span class=\"sort-mark\" aria-hidden=\"true\">↓</span></a>");
        await Assert.That(byDate).Contains("<a href=\"/admin/posts?sort=title&amp;dir=asc\">Title</a>");
        await Assert.That(byTitle).Matches("<th scope=\"col\" aria-sort=\"ascending\">\\s*<a href=\"/admin/posts\\?sort=title&amp;dir=desc\">Title");
        await Assert.That(byTitle).Contains("<a href=\"/admin/posts\">Date</a>");

        // The tabs and the filter keep the sort and the filter text.
        await Assert.That(byTitleDown).Contains("href=\"/admin/posts?q=e&amp;status=draft&amp;sort=title&amp;dir=desc\"");
        await Assert.That(byTitleDown).Contains("<input type=\"hidden\" name=\"sort\" value=\"title\" />");
        await Assert.That(byTitleDown).Contains("<input type=\"hidden\" name=\"dir\" value=\"desc\" />");
        await Assert.That(byDate).DoesNotContain("name=\"sort\"");
        await Assert.That(byDate).Contains("<button type=\"submit\">Filter</button>");

        // Published first, then scheduled, drafts.
        var statuses = Regex.Matches(byStatus, "<td><span class=\"pill (\\w+)\">").Select(m => m.Groups[1].Value).Distinct().ToList();
        await Assert.That(statuses).IsEquivalentTo(StatusOrder.Where(statuses.Contains).ToList(), TUnit.Assertions.Enums.CollectionOrdering.Matching);

        // Pages have no date: an unknown column is the default, by title.
        await Assert.That(pages).Matches("<th scope=\"col\" aria-sort=\"ascending\">\\s*<a href=\"/admin/pages\\?sort=title&amp;dir=desc\">Title");
        await Assert.That(pages).DoesNotContain(">Date<");
    }

    private static readonly string[] StatusOrder = ["published", "scheduled", "draft"];

    private static List<string> Titles(string html) =>
        [.. Regex.Matches(html, "<th scope=\"row\">\\s*<a href=\"[^\"]*\">([^<]*)</a>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value))];

    [Test]
    public async Task Authors_cannot_open_pages_or_other_peoples_posts()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);

        using var pages = await author.GetAsync(new Uri("/admin/pages", UriKind.Relative));
        using var post = await author.GetAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md", UriKind.Relative));

        await Assert.That(pages.Headers.Location?.AbsolutePath).IsEqualTo("/admin/forbidden");
        // T-0177: someone else's post answers as a missing one does.
        await Assert.That(post.StatusCode).IsEqualTo(HttpStatusCode.NotFound);

        // F-0087: the refusal says it's about the role, inside the admin, with a way back.
        using var forbidden = await author.GetAsync(new Uri("/admin/forbidden", UriKind.Relative));
        var html = WebUtility.HtmlDecode(await forbidden.Content.ReadAsStringAsync());
        await Assert.That(forbidden.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(html).Contains("<h1>For admins only</h1>");
        await Assert.That(html).Contains("Your role can't open this page or make this change.");
        await Assert.That(html).Contains("<a class=\"btn\" href=\"/admin/posts\">Back to your posts</a>");
        await Assert.That(html).Contains("<nav aria-label=\"Editor\">");
        await Assert.That(html).DoesNotContain("list of editors");
    }

    [Test]
    public async Task With_a_menu_of_its_own_a_page_says_so_instead_of_offering_the_menu_box()
    {
        using var copy = new SiteCopy();
        var about = Path.Combine(copy.Root, "content", "pages", "about.md");
        await File.WriteAllTextAsync(about, "---\nmenu: true\n" + (await File.ReadAllTextAsync(about))["---\n".Length..]);
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var page = await admin.GetStringAsync(new Uri("/admin/edit?path=pages%2Fabout.md", UriKind.Relative));
        using var saved = await Post(admin, "/admin/edit", page, "save", Fields(page));

        // The seed's site.json has a menu: the box would do nothing (F-0083).
        await Assert.That(page).DoesNotContain(">Show in the menu</label>");
        await Assert.That(page).Contains("The site has its own menu, so pages don&#x27;t add themselves to it.");
        await Assert.That(page).Contains("<a href=\"/admin/menu\">Menu</a>");
        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(await File.ReadAllTextAsync(about)).Contains("menu: true");
    }

    [Test]
    public async Task The_bar_shows_whats_stored_and_save_is_at_both_ends()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        // A save that fails with a changed status and slug (F-0091 L6): the bar keeps the stored ones.
        var page = await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md", UriKind.Relative));
        using var failed = await Post(admin, "/admin/edit", page, "save", [.. Fields(page), ("Status", "scheduled"), ("Slug", "renamed"), ("PublishAt", "")]);
        var html = await failed.Content.ReadAsStringAsync();

        await Assert.That(html).Contains("role=\"alert\"");
        await Assert.That(html).Contains("<span aria-current=\"page\">hello-world</span>");
        await Assert.That(html).Contains("<span class=\"pill published\">Published</span>");

        // No server preview (F-0093), no draft help (F-0099), and Save at the start and the end (L26).
        await Assert.That(page).DoesNotContain("value=\"preview\"");
        await Assert.That(page).DoesNotContain("Only editors see it.");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<button class=\"btn primary\" type=\"submit\" name=\"Action\" value=\"save\">Save</button>")).IsEqualTo(2);
        await Assert.That(page).Contains("<ws-media-picker for=\"image\" alt-for=\"image-alt\" mode=\"field\"");
    }

    [Test]
    public async Task A_scheduled_item_whose_time_has_come_shows_as_published_and_archived_ones_arent_counted()
    {
        using var copy = new SiteCopy();
        await File.WriteAllTextAsync(Path.Combine(copy.Root, "content", "posts", "due.md"), "---\ntitle: Due\nslug: due\ndate: 2026-01-01\nstatus: scheduled\npublish_at: 2026-01-01T09:00:00Z\n---\nText.\n");
        var hello = Path.Combine(copy.Root, "content", "posts", "hello-world.md");
        await File.WriteAllTextAsync(hello, "---\nstatus: archived\n" + (await File.ReadAllTextAsync(hello))["---\n".Length..]);
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var editor = await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fdue.md", UriKind.Relative));
        var list = await admin.GetStringAsync(new Uri("/admin/posts", UriKind.Relative));

        // F-0091 L5: public since its time, so the bar says Published, as the list does.
        await Assert.That(editor).Contains("<span class=\"pill published\">Published</span>");

        // F-0091 L9: the sidebar counts posts as the All tab does, without the archived one.
        var all = System.Text.RegularExpressions.Regex.Match(list, "All <span><span class=\"visually-hidden\">, </span>(\\d+)</span>").Groups[1].Value;
        await Assert.That(list).Contains($"<a href=\"/admin/posts\" aria-current=\"page\">Posts<span><span class=\"visually-hidden\">, </span>{all}</span></a>");
    }

    [Test]
    public async Task A_missing_admin_page_leads_back_to_the_editor()
    {
        var factory = shared.Factory;
        using var admin = Client(factory, EditorRole.Admin);
        using var visitor = factory.CreateClient();

        // F-0091 L15: only posts and pages are new; a missing admin page has a way back.
        using var banana = await admin.GetAsync(new Uri("/admin/new/banana", UriKind.Relative));
        using var missing = await admin.GetAsync(new Uri("/admin/no-such-screen", UriKind.Relative));
        var missingHtml = await missing.Content.ReadAsStringAsync();
        var bananaHtml = await banana.Content.ReadAsStringAsync();
        using var publicMissing = await visitor.GetAsync(new Uri("/no-such-page", UriKind.Relative));

        await Assert.That(banana.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(bananaHtml).Contains("<a class=\"btn\" href=\"/admin\">Back to the editor</a>");
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(missingHtml).Contains("Back to the editor");
        await Assert.That(await publicMissing.Content.ReadAsStringAsync()).DoesNotContain("Back to the editor");
    }

    [Test]
    public async Task A_refused_save_keeps_the_text_and_shows_nothing_of_the_item()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        var file = Path.Combine(copy.Root, "content", "posts", "hello-world.md");
        var before = await File.ReadAllTextAsync(file);

        // A role changed mid-edit, or a forged post: the item is someone else's (F-0087).
        var blank = await author.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var refused = await Post(author, "/admin/edit", blank, "save",
            ("Path", "posts/hello-world.md"), ("ETag", "x"), ("Title", "Mine"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "My long text."));
        var html = WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync());
        using var gone = await Post(author, "/admin/edit", blank, "save",
            ("Path", "posts/no-such-post.md"), ("ETag", "x"), ("Title", "Mine"), ("Slug", "no-such-post"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "My long text."));

        // T-0177: the same answer as for an item that's gone, so it says nothing of the item.
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(gone.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(WebUtility.HtmlDecode(await gone.Content.ReadAsStringAsync())).Contains("This item no longer exists, or your role can't save it");
        await Assert.That(html).Contains("This item no longer exists, or your role can't save it, so nothing was saved. Your text is still below");
        await Assert.That(html).Contains("My long text.");
        await Assert.That(html).DoesNotContain("revisions-heading");
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(before);
    }

    [Test]
    public async Task An_editors_first_save_gives_them_a_profile_when_they_have_none()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);

        // Signed in before profiles came from the sign-in (F-0088): the first save makes one.
        var blank = await author.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var saved = await Post(author, "/admin/new/post", blank, "save", ("Title", "First"), ("Slug", "first"), ("Status", "published"), ("Date", "2026-11-09"), ("Body", "Text."));
        var post = await factory.CreateClient().GetStringAsync(new Uri("/blog/first", UriKind.Relative));

        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "settings", "authors.json"))).Contains("\"name\": \"Test Editor\"");
        await Assert.That(post).Contains("by Test Editor");
    }

    [Test]
    public async Task An_error_is_marked_on_its_field_and_links_to_it()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var blank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var taken = await Post(admin, "/admin/new/post", blank, "save", ("Title", "Dup"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"));
        var html = await taken.Content.ReadAsStringAsync();

        await Assert.That(html).Contains("<p class=\"notice error\" role=\"alert\">The slug &#x27;hello-world&#x27; is already used by");
        await Assert.That(html).Contains("&quot;. <a href=\"#slug\">Go to the field</a></p>");
        await Assert.That(html).Matches("<input(?=[^>]*\\bid=\"slug\")(?=[^>]*\\baria-invalid=\"true\")[^>]*>");
        await Assert.That(html).DoesNotMatch("<input(?=[^>]*\\bid=\"title\")(?=[^>]*\\baria-invalid)[^>]*>");
        await Assert.That(html).Contains("admin/notice-focus");
    }

    [Test]
    public async Task An_author_writes_and_publishes_a_post()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);

        var blank = await author.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var save = await Post(author, "/admin/new/post", blank, "save", ("Title", "My first post"), ("Slug", "my-first-post"), ("Status", "published"), ("Date", "2026-11-09"), ("Body", "Hello **there**."));
        var mine = await author.GetStringAsync(new Uri("/admin/posts", UriKind.Relative));
        using var publicPage = await factory.CreateClient().GetAsync(new Uri("/blog/my-first-post", UriKind.Relative));

        await Assert.That(save.Headers.Location?.PathAndQuery).IsEqualTo("/admin/edit?path=posts%2Fmy-first-post.md");
        await Assert.That(mine).Contains("My first post");
        await Assert.That(publicPage.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "my-first-post.md"))).Contains("author: editor-");
    }

    [Test]
    public async Task Saves_in_the_editor_are_audited_with_what_changed()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        const string Hello = "/admin/edit?path=posts%2Fhello-world.md";

        // A published post's changes wait, then go public (ADR 0013); it's then saved straight
        // to the site, then archived; and a new post.
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var saved = await Post(admin, "/admin/edit", page, "save", [.. Fields(page), ("Title", "Hello, again")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var published = await Post(admin, "/admin/edit", page, "publish", Fields(page));
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var direct = await Post(admin, "/admin/edit", page, "publish", [.. Fields(page), ("Title", "Hello, at once")]);
        page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var archived = await Post(admin, "/admin/edit", page, "save", [.. Fields(page), ("Status", "archived")]);
        var blank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var created = await Post(admin, "/admin/new/post", blank, "save", ("Title", "New"), ("Slug", "new"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        var actions = audit.Select(e => $"{e.Actor} {e.Action} {e.Target}").ToList();

        await Assert.That(actions.Count).IsEqualTo(5);
        await Assert.That(actions[0]).IsEqualTo("editor@example.com item-created posts/new.md");
        await Assert.That(actions[1]).IsEqualTo("editor@example.com status-archived posts/hello-world.md");
        await Assert.That(actions[2]).IsEqualTo("editor@example.com item-saved posts/hello-world.md");
        await Assert.That(actions[3]).IsEqualTo("editor@example.com changes-published posts/hello-world.md");
        await Assert.That(actions[4]).IsEqualTo("editor@example.com changes-saved posts/hello-world.md");
    }

    [Test]
    public async Task The_edit_page_can_ask_for_the_stored_version()
    {
        // T-0141: the page notices a save made elsewhere before its own save conflicts.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        using var author = Client(factory, EditorRole.Author);
        const string State = "/admin/edit/state?path=posts%2Fhello-world.md";

        var page = await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md", UriKind.Relative));
        var opened = WebUtility.HtmlDecode(Regex.Match(page, "name=\"Form.ETag\" value=\"([^\"]*)\"").Groups[1].Value);
        using var before = await admin.GetAsync(new Uri(State, UriKind.Relative));
        var etagBefore = (await before.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("etag").GetString();
        using var saved = await Post(admin, "/admin/edit", page, "save", [.. Fields(page), ("Title", "Hello, again")]);
        using var after = await admin.GetAsync(new Uri(State, UriKind.Relative));
        var etagAfter = (await after.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("etag").GetString();
        using var missing = await admin.GetAsync(new Uri("/admin/edit/state?path=posts%2Fno-such-post.md", UriKind.Relative));
        using var othersPost = await author.GetAsync(new Uri(State, UriKind.Relative));

        await Assert.That(etagBefore).IsEqualTo(opened);
        await Assert.That(before.Headers.CacheControl?.NoStore).IsTrue();
        await Assert.That(etagAfter).IsNotEqualTo(opened);
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        // T-0177: someone else's post answers as a missing one does.
        await Assert.That(othersPost.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task A_save_without_changes_makes_no_version_and_says_so()
    {
        // F-0174: every press of Save made a version and an audit entry.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        const string Hello = "/admin/edit?path=posts%2Fhello-world.md";
        var file = Path.Combine(copy.Root, "content", "posts", "hello-world.md");

        // Saved and published: the public file (ADR 0013).
        var page = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        using var saved = await Post(admin, "/admin/edit", page, "publish", [.. Fields(page), ("Title", "Hello, again")]);
        var afterSave = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        var written = File.GetLastWriteTimeUtc(file);
        using var again = await Post(admin, "/admin/edit", afterSave, "publish", Fields(afterSave));
        var afterAgain = await admin.GetStringAsync(new Uri(Hello, UriKind.Relative));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);

        await Assert.That(afterSave).Contains("Saved and published.");
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(afterAgain).Contains("Nothing had changed, so no new version was saved.");
        await Assert.That(File.GetLastWriteTimeUtc(file)).IsEqualTo(written);
        await Assert.That(audit.Select(e => e.Action)).IsEquivalentTo(["item-saved"]);
    }

    [Test]
    public async Task A_file_written_by_hand_saved_without_changes_keeps_its_formatting()
    {
        // F-0177: the first save of the sample post rewrote its quotes and its tag list, so it made
        // a version the diff showed nothing in.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        const string Keyboard = "/admin/edit?path=posts%2Fa-keyboard-for-writing-prose.md";
        var file = Path.Combine(copy.Root, "content", "posts", "a-keyboard-for-writing-prose.md");
        var before = await File.ReadAllTextAsync(file);

        var page = await admin.GetStringAsync(new Uri(Keyboard, UriKind.Relative));
        using var form = new FormUrlEncodedContent(Forms.Values(page, "editor", "save"));
        using var saved = await admin.PostAsync(new Uri("/admin/edit", UriKind.Relative), form);
        var after = await admin.GetStringAsync(new Uri(Keyboard, UriKind.Relative));

        await Assert.That(before).Contains("title: \"A keyboard for writing prose\"");
        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(after).Contains("Nothing had changed, so no new version was saved.");
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(before);
    }

    [Test]
    public async Task Saving_a_page_keeps_the_dates_and_tags_it_doesnt_show()
    {
        // F-0119: the page's form posted no dates or tags, so a save dropped them.
        using var copy = new SiteCopy();
        var file = Path.Combine(copy.Root, "content", "pages", "about.md");
        await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file)).Replace("kind: page\n", "kind: page\nupdated: 2026-10-01\ntags: [notes]\n", StringComparison.Ordinal));
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var page = await admin.GetStringAsync(new Uri("/admin/edit?path=pages%2Fabout.md", UriKind.Relative));
        using var saved = await Post(admin, "/admin/edit?path=pages%2Fabout.md", page, "publish", [.. Fields(page), ("Title", "About, again")]);
        var text = await File.ReadAllTextAsync(file);

        await Assert.That(saved.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(text).Contains("About, again");
        await Assert.That(text).Contains("updated: 2026-10-01");
        await Assert.That(text).Contains("notes");
    }

    [Test]
    public async Task A_stale_save_shows_the_conflict_and_keeps_the_text()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var page = await admin.GetStringAsync(new Uri("/admin/edit?path=posts%2Fhello-world.md", UriKind.Relative));
        var fields = Fields(page);
        using var first = await Post(admin, "/admin/edit", page, "save", [.. fields, ("Title", "Hello, again")]);
        using var second = await Post(admin, "/admin/edit", page, "save", [.. fields, ("Title", "Hello, a third time"), ("Body", "My edit.")]);
        var html = await second.Content.ReadAsStringAsync();

        // F-0110: the merged text can be saved from the conflict page.
        using var merged = await Post(admin, "/admin/edit", html, "save", [.. Fields(html), ("Title", "Hello, merged"), ("Body", "My edit, merged.")]);

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(html).Contains("Someone saved this since you opened it");
        await Assert.That(html).Contains("My edit.");
        await Assert.That(merged.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        // A published post: the merged text waits with its other changes (ADR 0013).
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"))).Contains("My edit, merged.");
    }

    [Test]
    public async Task Invalid_input_is_reported_and_nothing_is_saved()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);

        var blank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var taken = await Post(admin, "/admin/new/post", blank, "save", ("Title", "Dup"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"));
        using var badDate = await Post(admin, "/admin/new/post", blank, "save", ("Title", "X"), ("Slug", "x"), ("Status", "draft"), ("Date", "yesterday"));
        using var longSlug = await Post(admin, "/admin/new/post", blank, "save", ("Title", "X"), ("Slug", string.Join('-', Enumerable.Repeat("word", 21))), ("Status", "draft"), ("Date", "2026-11-09"));

        await Assert.That(await taken.Content.ReadAsStringAsync()).Contains("already used by");
        await Assert.That(await badDate.Content.ReadAsStringAsync()).Contains("isn&#x27;t a date");
        await Assert.That(await longSlug.Content.ReadAsStringAsync()).Contains("The slug can be at most 100 characters long; this one has 104.");
        await Assert.That(blank).Contains("maxlength=\"100\"");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "posts", "x.md"))).IsFalse();
    }

    [Test]
    public async Task An_author_cant_tell_whether_an_item_they_may_not_edit_exists()
    {
        // T-0177: a missing item and someone else's get the same answer on every item page.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);

        foreach (var page in new[] { "/admin/edit?path={0}", "/admin/versions?path={0}", "/admin/diff?path={0}&version=1", "/admin/delete?path={0}", "/admin/edit/state?path={0}" })
        {
            using var theirs = await author.GetAsync(new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, page, "posts%2Fhello-world.md"), UriKind.Relative));
            using var missing = await author.GetAsync(new Uri(string.Format(System.Globalization.CultureInfo.InvariantCulture, page, "posts%2Fno-such-post.md"), UriKind.Relative));

            await Assert.That(theirs.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
            await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        }
    }

    [Test]
    public async Task A_slug_someone_else_has_or_had_isnt_named_or_taken_by_an_author()
    {
        // T-0177: an author learns no title of another editor's item from a taken slug, and can't
        // take over the earlier address that still leads to it; an admin can.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        using var admin = Client(factory, EditorRole.Admin);

        var blank = await author.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var taken = await Post(author, "/admin/new/post", blank, "save", ("Title", "Mine"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));
        using var earlier = await Post(author, "/admin/new/post", blank, "save", ("Title", "Mine"), ("Slug", "welcome"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));
        var takenHtml = WebUtility.HtmlDecode(await taken.Content.ReadAsStringAsync());
        var adminBlank = await admin.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var asAdmin = await Post(admin, "/admin/new/post", adminBlank, "save", ("Title", "Welcome"), ("Slug", "welcome"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "Text."));

        await Assert.That(takenHtml).Contains("The slug 'hello-world' is already used by another item.");
        await Assert.That(takenHtml).DoesNotContain("\"Hello, world\"");
        await Assert.That(WebUtility.HtmlDecode(await earlier.Content.ReadAsStringAsync())).Contains("The slug 'welcome' still leads to another item, which had it before; choose another.");
        await Assert.That(asAdmin.Headers.Location?.PathAndQuery).IsEqualTo("/admin/edit?path=posts%2Fwelcome.md");
    }

    [Test]
    public async Task A_posted_text_over_the_limit_is_never_parsed_for_the_page()
    {
        // T-0177: the word count and the unknown-languages check skip a text a save refuses for its
        // length, on a refused save and on someone else's item too.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        var body = "```nosuchlang\nx\n```\n\n" + string.Concat(Enumerable.Repeat("word ", (Weesite.Content.ContentDraft.MaxBodyLength / 5) + 1));

        var blank = await author.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var tooLong = await Post(author, "/admin/new/post", blank, "save", ("Title", "Long"), ("Slug", "long"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", body));
        using var theirs = await Post(author, "/admin/edit", blank, "save", ("Path", "posts/hello-world.md"), ("ETag", "x"), ("Title", "Long"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", body));
        using var shortText = await Post(author, "/admin/new/post", blank, "save", ("Title", "Short"), ("Slug", "hello-world"), ("Status", "draft"), ("Date", "2026-11-09"), ("Body", "```nosuchlang\nx\n```\n\nfour more words here"));
        var tooLongHtml = WebUtility.HtmlDecode(await tooLong.Content.ReadAsStringAsync());
        var theirsHtml = WebUtility.HtmlDecode(await theirs.Content.ReadAsStringAsync());
        var shortHtml = WebUtility.HtmlDecode(await shortText.Content.ReadAsStringAsync());

        await Assert.That(tooLongHtml).Contains("The text can be at most 100,000 characters");
        await Assert.That(tooLongHtml).Contains(">no words yet<");
        await Assert.That(tooLongHtml).DoesNotContain("No highlighting for nosuchlang");
        await Assert.That(theirs.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(theirsHtml).Contains(">no words yet<");
        await Assert.That(theirsHtml).DoesNotContain("No highlighting for nosuchlang");
        await Assert.That(shortHtml).Contains("No highlighting for nosuchlang");
        await Assert.That(shortHtml).DoesNotContain(">0 words");
    }

    [Test]
    public async Task An_editor_gets_one_render_on_demand_at_a_time()
    {
        // T-0177: the preview, the exports and MCP's preview_item share one turn per editor; the
        // next waits for it, up to a while.
        var gate = new RenderGate();
        var editor = EditorClaims.Principal("Test", "test-user", "editor@example.com", "Test Editor", EditorRole.Author);
        var other = EditorClaims.Principal("Test", "other-user", "other@example.com", "Other Editor", EditorRole.Author);

        var first = await gate.EnterAsync(editor, TimeSpan.Zero, CancellationToken.None);
        var second = await gate.EnterAsync(editor, TimeSpan.FromMilliseconds(50), CancellationToken.None);
        using var theirs = await gate.EnterAsync(other, TimeSpan.Zero, CancellationToken.None);
        var waiting = gate.EnterAsync(editor, TimeSpan.FromSeconds(10), CancellationToken.None);
        first!.Dispose();
        first.Dispose();
        using var after = await waiting;
        var twice = await gate.EnterAsync(editor, TimeSpan.Zero, CancellationToken.None);

        await Assert.That(first).IsNotNull();
        await Assert.That(second).IsNull();
        await Assert.That(theirs).IsNotNull();
        await Assert.That(after).IsNotNull();
        await Assert.That(twice).IsNull();
    }

    [Test]
    public async Task The_preview_waits_its_turn_while_another_render_of_the_editors_runs()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var editor = Client(factory, EditorRole.Author);
        var page = await editor.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        var token = Forms.Token().Match(page).Groups[1].Value;

        using var turn = await factory.Services.GetRequiredService<RenderGate>().EnterAsync(EditorClaims.Principal("Test", "test-user", "editor@example.com", "Test Editor", EditorRole.Author), TimeSpan.Zero, CancellationToken.None);
        using var form = new FormUrlEncodedContent([new("markdown", "Busy."), new("__RequestVerificationToken", token)]);
        using var refused = await editor.PostAsync(new Uri("/admin/preview", UriKind.Relative), form);
        turn!.Dispose();
        using var again = new FormUrlEncodedContent([new("markdown", "Free."), new("__RequestVerificationToken", token)]);
        using var rendered = await editor.PostAsync(new Uri("/admin/preview", UriKind.Relative), again);

        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(rendered.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task Preview_endpoint_renders_markdown_for_editors_only()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var editor = Client(factory, EditorRole.Author);
        using var visitor = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        var page = await editor.GetStringAsync(new Uri("/admin/new/post", UriKind.Relative));
        using var form = new FormUrlEncodedContent([new("markdown", "Some **bold** <b>html</b>"), new("__RequestVerificationToken", Forms.Token().Match(page).Groups[1].Value)]);
        using var rendered = await editor.PostAsync(new Uri("/admin/preview", UriKind.Relative), form);
        using var noToken = new FormUrlEncodedContent([new("markdown", "x")]);
        using var refused = await editor.PostAsync(new Uri("/admin/preview", UriKind.Relative), noToken);
        using var anonymous = new FormUrlEncodedContent([new("markdown", "x")]);
        using var signedOut = await visitor.PostAsync(new Uri("/admin/preview", UriKind.Relative), anonymous);

        await Assert.That(await rendered.Content.ReadAsStringAsync()).IsEqualTo("<p data-line=\"1\">Some <strong>bold</strong> &lt;b&gt;html&lt;/b&gt;</p>\n");
        await Assert.That(rendered.Headers.GetValues("Weesite-Words")).IsEquivalentTo(["3"]);
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(signedOut.StatusCode).IsEqualTo(HttpStatusCode.Redirect);

        // T-0122: text over the limit isn't rendered.
        using var tooLong = new FormUrlEncodedContent([new("markdown", new string('a', Weesite.Content.ContentDraft.MaxBodyLength + 1)), new("__RequestVerificationToken", Forms.Token().Match(page).Groups[1].Value)]);
        using var refusedLong = await editor.PostAsync(new Uri("/admin/preview", UriKind.Relative), tooLong);
        await Assert.That(refusedLong.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
        await Assert.That(await refusedLong.Content.ReadAsStringAsync()).StartsWith("Too long to preview");
    }

    [Test]
    public async Task Authors_upload_an_image_and_get_the_markdown_to_paste()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        var png = await File.ReadAllBytesAsync(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));

        var page = await author.GetStringAsync(new Uri("/admin/media", UriKind.Relative));
        using var noAlt = await Upload(author, page, "square.png", png, alt: "");
        using var uploaded = await Upload(author, page, "square.png", png, alt: "A blue square");
        var after = await author.GetStringAsync(uploaded.Headers.Location!);
        using var fake = await Upload(author, page, "fake.png", "not an image"u8.ToArray(), alt: "x");
        using var noToken = await Upload(author, null, "square.png", png, alt: "x");
        using var empty = await Upload(author, page, "empty.txt", [], alt: "");

        await Assert.That(noAlt.Headers.Location?.OriginalString).Contains("error=");
        await Assert.That(uploaded.Headers.Location?.OriginalString).Contains("uploaded=");
        await Assert.That(after).Contains("![A blue square](/media/");
        await Assert.That(WebUtility.HtmlDecode(await author.GetStringAsync(fake.Headers.Location!))).Contains("isn't a readable image");
        await Assert.That(noToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

        // F-0091 L11: an empty file is told apart from no file.
        await Assert.That(await author.GetStringAsync(empty.Headers.Location!)).Contains("The file is empty.");
    }

    [Test]
    public async Task Admin_pages_show_only_notices_the_site_wrote()
    {
        // T-0177: text put in a link's address isn't shown as a notice, and the Markdown to paste
        // comes only from a stored file, with its stored description.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        using var author = Client(factory, EditorRole.Author);
        var png = await File.ReadAllBytesAsync(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));

        var media = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/media?error=Sign+in+again+elsewhere", UriKind.Relative)));
        var snippet = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/media?uploaded=" + Uri.EscapeDataString("x-y](https://elsewhere.example/)[z.pdf"), UriKind.Relative)));
        var missing = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/media?uploaded=0123456789ab-nothing.pdf&alt=Elsewhere", UriKind.Relative)));
        using var upload = await Upload(admin, await admin.GetStringAsync(new Uri("/admin/media", UriKind.Relative)), "square.png", png, alt: "A blue square");
        var stored = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(upload.Headers.Location!.OriginalString + "&alt=Elsewhere", UriKind.Relative)));
        var deleted = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/media?deleted=Sign+in+again", UriKind.Relative)));
        var backup = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/backup?importError=Sign+in+again+elsewhere", UriKind.Relative)));
        var posts = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri("/admin/posts?deleted=Sign+in+again", UriKind.Relative)));

        // A notice the site sealed shows (for the editor it was sealed for: AdminNotices_open_only_for_the_editor_they_were_sealed_for).
        var page = await author.GetStringAsync(new Uri("/admin/media", UriKind.Relative));
        using var refused = await Upload(author, page, "fake.png", "not an image"u8.ToArray(), alt: "x");
        var asAuthor = WebUtility.HtmlDecode(await author.GetStringAsync(refused.Headers.Location!));

        await Assert.That(media).DoesNotContain("Sign in again");
        await Assert.That(snippet).DoesNotContain("](https://elsewhere.example/)");
        await Assert.That(snippet).DoesNotContain("id=\"snippet\"");
        await Assert.That(missing).DoesNotContain("id=\"snippet\"");
        await Assert.That(stored).Contains("id=\"snippet\"");
        await Assert.That(stored).Contains("![A blue square](/media/");
        await Assert.That(stored).DoesNotContain("![Elsewhere]");
        await Assert.That(deleted).DoesNotContain("Sign in again");
        await Assert.That(backup).DoesNotContain("Sign in again");
        await Assert.That(posts).DoesNotContain("Sign in again");
        await Assert.That(asAuthor).Contains("isn't a readable image");
    }

    [Test]
    public async Task AdminNotices_open_only_for_the_editor_they_were_sealed_for()
    {
        // T-0177: a notice sealed in one editor's session shows nothing in another's, nor does
        // text that wasn't sealed.
        var services = new ServiceCollection().AddDataProtection().Services.BuildServiceProvider();
        Microsoft.AspNetCore.Http.HttpContext As(string email) => new Microsoft.AspNetCore.Http.DefaultHttpContext
        {
            RequestServices = services,
            User = EditorClaims.Principal("Test", "x", email, null, EditorRole.Author),
        };

        var sealedNotice = Uri.UnescapeDataString(AdminNotices.Seal(As("ada@example.com"), "The file is empty."));

        await Assert.That(AdminNotices.Open(As("ADA@example.com"), sealedNotice)).IsEqualTo("The file is empty.");
        await Assert.That(AdminNotices.Open(As("bob@example.com"), sealedNotice)).IsNull();
        await Assert.That(AdminNotices.Open(As("ada@example.com"), "The file is empty.")).IsNull();
    }

    [Test]
    [Arguments("image", HttpStatusCode.Forbidden)]
    [Arguments("video", HttpStatusCode.Forbidden)]
    [Arguments("iframe", HttpStatusCode.Forbidden)]
    [Arguments("document", HttpStatusCode.OK)]
    [Arguments("empty", HttpStatusCode.OK)]
    [Arguments(null, HttpStatusCode.OK)]
    public async Task Admin_addresses_dont_load_as_a_pages_images_or_frames(string? destination, HttpStatusCode status)
    {
        // T-0177: an image on a page, the site's own address included, can't make an editor's
        // browser call an admin address that does something, such as the audit log's export.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory, EditorRole.Admin);
        var audit = factory.Services.GetRequiredService<IAuditLog>();

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/admin/audit/export.csv", UriKind.Relative));
        if (destination is not null)
        {
            request.Headers.Add("Sec-Fetch-Dest", destination);
        }

        using var response = await admin.SendAsync(request);
        var log = await audit.LatestAsync(5, CancellationToken.None);

        await Assert.That(response.StatusCode).IsEqualTo(status);
        await Assert.That(log.Any(e => e.Action == "audit-exported")).IsEqualTo(status == HttpStatusCode.OK);
    }

    [Test]
    public async Task The_media_picker_lists_files_and_uploads_as_json()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        using var anonymous = factory.CreateClient(new() { AllowAutoRedirect = false });
        var png = await File.ReadAllBytesAsync(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));
        author.DefaultRequestHeaders.Accept.ParseAdd("application/json");

        using var signedOut = await anonymous.GetAsync(new Uri("/admin/media.json", UriKind.Relative));
        var page = await author.GetStringAsync(new Uri("/admin/media", UriKind.Relative));
        using var uploaded = await Upload(author, page, "Blue Square.png", png, alt: "A [blue] square");
        using var refused = await Upload(author, page, "square.png", png, alt: " ");
        var list = await author.GetStringAsync(new Uri("/admin/media.json", UriKind.Relative));

        using var files = System.Text.Json.JsonDocument.Parse(list);
        var paths = files.RootElement.EnumerateArray().Select(f => f.GetProperty("path").GetString()).ToList();
        var sample = files.RootElement.EnumerateArray().Single(f => f.GetProperty("name").GetString() == "b368a21f9e93-blue-square.png");
        await Assert.That(paths).Contains("/media/b368a21f9e93-blue-square.png");
        await Assert.That(paths).DoesNotContain(p => p!.EndsWith("w.webp", StringComparison.Ordinal));
        await Assert.That(sample.GetProperty("isImage").GetBoolean()).IsTrue();
        await Assert.That(sample.GetProperty("thumbnail").GetString()).IsNotNull();

        // F-0139: the description comes back with the file, for the picker and the media page.
        await Assert.That(sample.GetProperty("alt").GetString()).IsEqualTo("A [blue] square");
        await Assert.That(sample.GetProperty("markdown").GetString()).IsEqualTo("![A blue square](/media/b368a21f9e93-blue-square.png)");
        await Assert.That(await author.GetStringAsync(new Uri("/admin/media?q=blue", UriKind.Relative))).Contains(">![A blue square](/media/b368a21f9e93-blue-square.png)</code>");
        await Assert.That(signedOut.Headers.Location?.AbsolutePath).IsEqualTo("/admin/sign-in");
        await Assert.That(uploaded.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await uploaded.Content.ReadAsStringAsync()).Contains("![A blue square](/media/b368a21f9e93-blue-square.png)");
        await Assert.That(refused.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(await refused.Content.ReadAsStringAsync()).Contains("\"error\"");
    }

    [Test]
    public async Task The_media_page_lists_files_as_cards_and_filters_them_by_name()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var author = Client(factory, EditorRole.Author);
        var png = await File.ReadAllBytesAsync(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));

        var page = await author.GetStringAsync(new Uri("/admin/media", UriKind.Relative));
        using var image = await Upload(author, page, "square.png", png, alt: "A blue square");
        using var text = await Upload(author, page, "notes.txt", "Some notes."u8.ToArray(), alt: "");
        var all = WebUtility.HtmlDecode(await author.GetStringAsync(new Uri("/admin/media", UriKind.Relative)));
        var filtered = await author.GetStringAsync(new Uri("/admin/media?q=SQUARE", UriKind.Relative));

        await Assert.That(all).Contains("<span class=\"count\">2 files</span>");
        await Assert.That(all).Contains("96 × 96");
        await Assert.That(all).Contains("TXT · download");
        await Assert.That(all).Contains("[notes.txt](/media/");
        await Assert.That(filtered).Contains("square.png");
        await Assert.That(filtered).DoesNotContain("notes.txt</a>");
    }

    // Posts the media page's upload form (multipart), with the page's token unless page is null.
    private static async Task<HttpResponseMessage> Upload(HttpClient client, string? page, string name, byte[] data, string alt)
    {
        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(data);
        form.Add(file, "file", name);
        using var altField = new StringContent(alt);
        form.Add(altField, "alt");
        using var token = new StringContent(page is null ? "" : Forms.Token().Match(page).Groups[1].Value);
        if (page is not null)
        {
            form.Add(token, "__RequestVerificationToken");
        }

        return await client.PostAsync(new Uri("/admin/media", UriKind.Relative), form);
    }

    [Test]
    public async Task The_posts_list_filters_by_text_and_status()
    {
        var factory = shared.Factory;
        using var admin = Client(factory, EditorRole.Admin);

        var drafts = await admin.GetStringAsync(new Uri("/admin/posts?status=draft", UriKind.Relative));
        var tagged = await admin.GetStringAsync(new Uri("/admin/posts?q=%23haskell", UriKind.Relative));
        var none = await admin.GetStringAsync(new Uri("/admin/posts?q=zzzqqq", UriKind.Relative));
        var home = await admin.GetStringAsync(new Uri("/admin", UriKind.Relative));

        await Assert.That(drafts).Contains("Notes for a future post");
        await Assert.That(drafts).DoesNotContain("Moving from Bicep to OpenTofu");
        await Assert.That(drafts).Contains("<a href=\"/admin/posts?status=draft\" aria-current=\"page\">Drafts <span><span class=\"visually-hidden\">, </span>5</span></a>");
        await Assert.That(tagged).Contains("A weekend with Haskell");

        // T-0123: the tags in a row are separate words for a screen reader, not "#haskell#notes".
        await Assert.That(tagged).Matches("#haskell</span>\\s*<span class=\"tag[^\"]*\"><span class=\"visually-hidden\">, </span>#notes</span>");
        await Assert.That(tagged).DoesNotContain("Moving from Bicep to OpenTofu");
        await Assert.That(tagged).Contains("<a href=\"/admin/posts?q=%23haskell&amp;status=draft\">Drafts <span><span class=\"visually-hidden\">, </span>0</span></a>");
        await Assert.That(none).Contains("Nothing matches.");
        await Assert.That(home).Contains("<h1>Posts</h1>");
    }

    [Test]
    public async Task The_lists_refresh_with_their_filter_and_tab_but_without_a_notice()
    {
        var factory = shared.Factory;
        using var admin = Client(factory, EditorRole.Admin);

        var posts = await admin.GetStringAsync(new Uri("/admin/posts?q=%23haskell&status=draft&deleted=Old", UriKind.Relative));
        var pages = await admin.GetStringAsync(new Uri("/admin/pages", UriKind.Relative));
        var media = await admin.GetStringAsync(new Uri("/admin/media?show=unused&deleted=old.png", UriKind.Relative));
        var odd = await admin.GetStringAsync(new Uri("/admin/posts?status=a%26b", UriKind.Relative));

        await Assert.That(posts).Contains("<a class=\"btn refresh\" href=\"/admin/posts?q=%23haskell&amp;status=draft\">");
        await Assert.That(pages).Contains("<a class=\"btn refresh\" href=\"/admin/pages\">");
        await Assert.That(media).Contains("<a class=\"btn refresh\" href=\"/admin/media?show=unused\">");
        await Assert.That(odd).Contains("<a class=\"btn refresh\" href=\"/admin/posts\">");
        await Assert.That(posts).Contains("Refresh</a>");
    }

    // Posts the editor form the way the browser does: its hidden fields and token, the given
    // fields (as Form.*), and the button pressed.
    internal static async Task<HttpResponseMessage> Post(HttpClient client, string path, string page, string action, params (string Name, string Value)[] fields)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["_handler"] = "editor",
            ["__RequestVerificationToken"] = Forms.Token().Match(page).Groups[1].Value,
            ["Action"] = action,
        };
        foreach (Match hidden in Hidden().Matches(page))
        {
            values[hidden.Groups[1].Value] = WebUtility.HtmlDecode(hidden.Groups[2].Value);
        }

        foreach (var (name, value) in fields)
        {
            values["Form." + name] = value;
        }

        using var form = new FormUrlEncodedContent(values);
        return await client.PostAsync(new Uri(path, UriKind.Relative), form);
    }

    // The visible fields as the page filled them, to post an edit unchanged but for a few.
    internal static (string Name, string Value)[] Fields(string page) =>
    [
        .. InputTag().Matches(page)
            .Select(m => m.Value)
            .Where(tag => !tag.Contains("type=\"hidden\"", StringComparison.Ordinal) && !tag.Contains("type=\"radio\"", StringComparison.Ordinal) && !tag.Contains("type=\"checkbox\"", StringComparison.Ordinal))
            .Select(tag => (Name: Attribute(tag, "name"), Value: Attribute(tag, "value")))
            .Where(f => f.Name.StartsWith("Form.", StringComparison.Ordinal))
            .Select(f => (f.Name["Form.".Length..], WebUtility.HtmlDecode(f.Value))),
        ("Body", WebUtility.HtmlDecode(Textarea().Match(page).Groups[1].Value)),
        ("Status", "published"),
    ];

    [GeneratedRegex("<input type=\"hidden\" name=\"(Form\\.[A-Za-z]+)\" value=\"([^\"]*)\"", RegexOptions.NonBacktracking)]
    private static partial Regex Hidden();

    private static string Attribute(string tag, string name) =>
        Regex.Match(tag, $" {name}=\"([^\"]*)\"").Groups[1].Value;

    [GeneratedRegex("<input [^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex InputTag();

    [GeneratedRegex("<textarea[^>]*name=\"Form\\.Body\"[^>]*>([^<]*)</textarea>", RegexOptions.NonBacktracking)]
    private static partial Regex Textarea();
}
