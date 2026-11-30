using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>Moderation: who moderates what, on the post and on the admin's Comments page, one at a time or several at once.</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task Several_waiting_comments_are_approved_or_rejected_together()
    {
        using var copy = new SiteCopy();
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (first, _) = await SendAsync(client, site, "Ada", "First of a flood");
        var (second, _) = await SendAsync(client, site, "Bob", "Second of a flood");
        var (third, _) = await SendAsync(client, site, "Cy", "Kept waiting");
        var page = await admin.GetStringAsync(new Uri("/admin/comments?tab=waiting", UriKind.Relative));

        // A checkbox per waiting comment, tied to the bulk form, each with its own name.
        await Assert.That(page).Contains("<form id=\"bulk-moderation\"");
        await Assert.That(Selections(page)).Count().IsEqualTo(3);
        await Assert.That(page).Contains("Select the comment by Ada");

        using var approved = await BulkAsync(admin, page, "approve", first, second);
        var after = await admin.GetStringAsync(approved.Headers.Location);

        await Assert.That(approved.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=bulk-approved&n=2&left=0");
        await Assert.That(Stored(site).Single(c => c.Id == first).Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(Stored(site).Single(c => c.Id == second).Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(Stored(site).Single(c => c.Id == third).Status).IsEqualTo(CommentStatus.Pending);
        await Assert.That(after).Contains("Approved: 2.");
        await Assert.That(after).DoesNotContain("Left alone");

        // One waiting comment left: nothing to do several at once, so no bulk form.
        await Assert.That(after).DoesNotContain("bulk-moderation");
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);
        await Assert.That(audit.Count(e => e.Action == "comment-approved")).IsEqualTo(2);
    }

    [Test]
    public async Task A_comment_that_changed_since_the_page_is_left_alone_in_a_bulk_action()
    {
        using var copy = new SiteCopy();
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (decided, _) = await SendAsync(client, site, "Ada", "Decided by someone else");
        var (waiting, _) = await SendAsync(client, site, "Bob", "Still waiting");
        var page = await admin.GetStringAsync(new Uri("/admin/comments?tab=waiting", UriKind.Relative));

        // Another moderator approves one after this page was shown (F-0209).
        await Moderate(admin, "approve", decided);
        using var rejected = await BulkAsync(admin, page, "reject", decided, waiting);
        var after = await admin.GetStringAsync(rejected.Headers.Location);

        await Assert.That(rejected.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=bulk-rejected&n=1&left=1");
        await Assert.That(Stored(site).Single(c => c.Id == decided).Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(Stored(site).Single(c => c.Id == waiting).Status).IsEqualTo(CommentStatus.Rejected);
        await Assert.That(after).Contains("Rejected: 1.");
        await Assert.That(after).Contains("Left alone, as they changed since the page showed them or are gone: 1.");
    }

    [Test]
    public async Task A_bulk_action_needs_a_choice_and_ticked_comments()
    {
        using var copy = new SiteCopy();
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (one, _) = await SendAsync(client, site, "Ada", "One");
        var (two, _) = await SendAsync(client, site, "Bob", "Two");
        var page = await admin.GetStringAsync(new Uri("/admin/comments?tab=waiting", UriKind.Relative));

        using var none = await BulkAsync(admin, page, "approve");
        using var unknown = await BulkAsync(admin, page, "delete", one, two);
        using var forged = await PostBulkAsync(admin, page, "approve", values: ["not-an-id|0|" + PostPath, "|" + PostPath]);
        var afterNone = await admin.GetStringAsync(none.Headers.Location);

        await Assert.That(none.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=bulk-none");
        await Assert.That(afterNone).Contains("Tick the comments to approve or reject first.");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(forged.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=bulk-none");
        await Assert.That(Stored(site).All(c => c.Status == CommentStatus.Pending)).IsTrue();
    }

    [Test]
    [ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
    public async Task A_bulk_actions_counts_that_arent_counts_read_as_none(SharedSite shared)
    {
        // F-0327: n and left were int parameters, so n=x answered 500, and a negative count showed.
        using var admin = Client(shared.Factory);
        using var text = await admin.GetAsync(new Uri("/admin/comments?tab=waiting&done=bulk-approved&n=x&left=y", UriKind.Relative));
        var negative = await admin.GetStringAsync(new Uri("/admin/comments?tab=waiting&done=bulk-rejected&n=-3&left=-2", UriKind.Relative));
        var counted = await admin.GetStringAsync(new Uri("/admin/comments?tab=waiting&done=bulk-approved&n=2&left=1", UriKind.Relative));

        await Assert.That(text.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(await text.Content.ReadAsStringAsync()).Contains("Approved: 0.").And.DoesNotContain("Left alone");
        await Assert.That(negative).Contains("Rejected: 0.").And.DoesNotContain("Rejected: -3.").And.DoesNotContain("Left alone");
        await Assert.That(counted).Contains("Approved: 2.").And.Contains("Left alone, as they changed since the page showed them or are gone: 1.");
    }

    [Test]
    public async Task Approving_publishes_what_the_moderator_saw_and_refuses_a_comment_changed_since()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (id, token) = await SendAsync(client, site, "Ada", "What the moderator reads");
        var seen = VersionOn(await admin.GetStringAsync(new Uri("/admin/comments", UriKind.Relative)), id);
        await Edit(client, site, id, token, "Something else entirely");

        // From the Comments page, and on the post: refused, and nothing changes.
        using var stale = await Moderate(admin, "approve", id, version: seen);
        using var onPost = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id, decision = "approve", version = seen });
        using var withoutVersion = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id, decision = "approve" });
        var notice = await admin.GetStringAsync(new Uri(stale.Headers.Location!.ToString(), UriKind.Relative));
        var unchanged = Stored(site).Single();

        await Assert.That(seen).IsNotEmpty();
        await Assert.That(stale.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=changed");
        await Assert.That(notice).Contains("role=\"alert\">That comment changed since the page showed it");
        await Assert.That(onPost.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await Json(onPost)).GetProperty("error").GetString()).IsEqualTo("changed");
        await Assert.That(withoutVersion.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(unchanged.Status).IsEqualTo(CommentStatus.Pending);
        await Assert.That(unchanged.Text).IsEqualTo("Something else entirely");

        // Read again, the new text is approved.
        using var approved = await Moderate(admin, "approve", id);
        await Assert.That(approved.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=approved");
        await Assert.That(await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative))).Contains("Something else entirely");
    }

    [Test]
    public async Task A_comment_its_writer_deleted_isnt_brought_back_by_a_moderator()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        // A published one with an edit waiting: deleted, it leaves its marker.
        var (published, publishedToken) = await SendAsync(client, site, "Ada", "Published, then taken back");
        await Moderate(admin, "approve", published);
        await Edit(client, site, published, publishedToken, "An edit to approve");
        var (waiting, waitingToken) = await SendAsync(client, site, "Bob", "Never published");
        var listed = await admin.GetFromJsonAsync<List<OwnComment>>(new Uri($"/visitor/comments/moderation?post={Post}", UriKind.Relative));
        using var deletedPublished = await Own(client, HttpMethod.Delete, published, publishedToken);
        using var deletedWaiting = await Own(client, HttpMethod.Delete, waiting, waitingToken);

        using var approveEdit = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = published, decision = "approve", version = listed!.Single(c => c.Id == published).Version });
        using var approveGone = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = waiting, decision = "approve", version = listed!.Single(c => c.Id == waiting).Version });

        await Assert.That(deletedPublished.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(deletedWaiting.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(approveEdit.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(approveGone.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        var marker = Stored(site).Single();
        await Assert.That(marker.Id).IsEqualTo(published);
        await Assert.That(marker.Status).IsEqualTo(CommentStatus.Deleted);
        await Assert.That(marker.Text).IsEmpty();
        await Assert.That(marker.PendingText).IsNull();
    }

    [Test]
    public async Task A_change_meanwhile_is_read_again_and_the_decision_made_on_what_is_there()
    {
        var racing = new RacingStore(new MemoryCommentStore());
        await using var root = new SiteFactory();
        await using var site = Site(root, more: b => b.ConfigureTestServices(s => s.AddSingleton<ICommentStore>(racing)));
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        // A moderator approves it while its writer saves an edit: the edit waits beside it.
        var (id, token) = await SendAsync(client, site, "Ada", "Before");
        racing.Meanwhile = c => c with { Status = CommentStatus.Approved, Moderated = DateTimeOffset.UtcNow };
        var edited = await Json(await Edit(client, site, id, token, "After"));
        var afterEdit = Stored(site).Single();

        // Its writer edits it while a moderator approves what they read: refused.
        var version = (await admin.GetFromJsonAsync<List<OwnComment>>(new Uri($"/visitor/comments/moderation?post={Post}", UriKind.Relative)))!.Single().Version;
        racing.Meanwhile = c => c with { PendingText = "Swapped in meanwhile" };
        using var approve = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id, decision = "approve", version });
        var afterApprove = Stored(site).Single();

        // Rejecting without a version is decided again on what's there now.
        racing.Meanwhile = c => c with { PendingText = "Swapped once more" };
        using var reject = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id, decision = "reject" });
        var afterReject = Stored(site).Single();

        await Assert.That(edited.GetProperty("status").GetString()).IsEqualTo("approved");
        await Assert.That(afterEdit.Text).IsEqualTo("Before");
        await Assert.That(afterEdit.PendingText).IsEqualTo("After");
        await Assert.That(approve.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(afterApprove.Text).IsEqualTo("Before");
        await Assert.That(afterApprove.PendingText).IsEqualTo("Swapped in meanwhile");
        await Assert.That(reject.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(afterReject.Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(afterReject.PendingText).IsNull();
        await Assert.That(afterReject.Text).IsEqualTo("Before");
    }

    [Test]
    public async Task On_the_post_reject_drops_an_edit_and_remove_takes_a_published_comment_off()
    {
        using var copy = new SiteCopy();
        await File.WriteAllTextAsync(
            Path.Combine(copy.Root, "content", "posts", "mine.md"),
            $"---\ntitle: Mine\nslug: mine\ndate: 2026-11-01\nauthor: {EditorRights.AuthorId("editor@example.com")}\n---\n\nMy post.\n");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);
        using var author = Client(site, EditorRole.Author);

        var (id, token) = await SendAsync(client, site, "Ada", "Published words");
        var (pending, _) = await SendAsync(client, site, "Bob", "Still waiting");
        var (onMine, _) = await SendAsync(client, site, "Cy", "On the author's post", post: "mine");
        await Moderate(admin, "approve", id);
        await Moderate(admin, "approve", onMine, post: "posts/mine.md");
        await Edit(client, site, id, token, "An edit");

        // F-0210: reject drops the edit, and the published text stays; nothing else waits then.
        using var rejectEdit = await Decide(admin, Post, id, "reject");
        var afterReject = Stored(site).Single(c => c.Id == id);
        using var rejectPublished = await Decide(admin, Post, id, "reject");

        // Remove takes it off, with an edit waiting or not; never one that isn't published.
        await Edit(client, site, id, token, "Another edit");
        using var removePending = await Decide(admin, Post, pending, "remove");
        using var byAuthor = await Decide(author, "mine", onMine, "remove");
        using var removed = await Decide(admin, Post, id, "remove");
        var afterRemove = Stored(site).Single(c => c.Id == id);
        var mineAfterAuthor = Stored(site).Single(c => c.Id == onMine).Status;

        // Q-0017: only an admin takes a removal back, as only they remove.
        using var removeMine = await Decide(admin, "mine", onMine, "remove");
        using var restoreByAuthor = await Decide(author, "mine", onMine, "approve", Stored(site).Single(c => c.Id == onMine).Stamp);
        var stillRemoved = Stored(site).Single(c => c.Id == onMine);

        await Assert.That(rejectEdit.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(afterReject.Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(afterReject.PendingText).IsNull();
        await Assert.That(afterReject.Text).IsEqualTo("Published words");
        await Assert.That(rejectPublished.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await Json(rejectPublished)).GetProperty("error").GetString()).IsEqualTo("nothing-waiting");
        await Assert.That(removePending.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That((await Json(removePending)).GetProperty("error").GetString()).IsEqualTo("not-published");
        await Assert.That(byAuthor.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await Json(byAuthor)).GetProperty("message").GetString()).IsEqualTo("Only an admin can remove a published comment, or approve a removed one again.");
        await Assert.That(removeMine.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(restoreByAuthor.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(stillRemoved.Status).IsEqualTo(CommentStatus.Removed);
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(afterRemove.Status).IsEqualTo(CommentStatus.Removed);
        await Assert.That(afterRemove.PendingText).IsNull();
        await Assert.That(Stored(site).Single(c => c.Id == pending).Status).IsEqualTo(CommentStatus.Pending);
        await Assert.That(mineAfterAuthor).IsEqualTo(CommentStatus.Approved);
    }

    [Test]
    public async Task The_moderation_answers_speak_the_sites_language()
    {
        using var copy = new SiteCopy();
        Rewrite(copy, json => json["language"] = "hu");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var visitor = site.CreateClient();
        using var admin = AdminClient(site);

        using var forbidden = await visitor.GetAsync(new Uri($"/visitor/comments/moderation?post={Post}", UriKind.Relative));
        using var decided = await visitor.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = "x", decision = "approve" });
        var (id, _) = await SendAsync(visitor, site, "Ada", "Szia");
        using var nothing = await Decide(admin, Post, id, "remove");

        await Assert.That((await Json(forbidden)).GetProperty("message").GetString()).IsEqualTo("Jelentkezz be olyan szerkesztőként, aki moderálhatja ennek a bejegyzésnek a hozzászólásait.");
        await Assert.That((await Json(decided)).GetProperty("message").GetString()).StartsWith("Jelentkezz be");
        await Assert.That((await Json(nothing)).GetProperty("message").GetString()).IsEqualTo("Ez a hozzászólás nem jelent meg, így nincs mit eltávolítani.");
    }

    [Test]
    public async Task Moderators_approve_and_reject_on_the_post_and_admins_remove_published_ones()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var visitor = site.CreateClient();
        using var admin = AdminClient(site);
        using var author = Client(site, EditorRole.Author);

        var (first, _) = await SendAsync(visitor, site, "Ada", "First waiting.");
        var (second, _) = await SendAsync(visitor, site, "Bob", "Second waiting.");
        using var forVisitor = await visitor.GetAsync(new Uri($"/visitor/comments/moderation?post={Post}", UriKind.Relative));
        var waiting = await admin.GetFromJsonAsync<List<OwnComment>>(new Uri($"/visitor/comments/moderation?post={Post}", UriKind.Relative));
        var version = waiting!.Single(c => c.Id == first).Version;
        using var byVisitor = await visitor.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = first, decision = "approve", version });
        using var approved = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = first, decision = "approve", version });
        using var rejected = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = second, decision = "reject" });
        var page = await visitor.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        // An author can't take back a published comment on someone else's post; an admin can.
        using var byAuthor = await author.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = first, decision = "remove" });
        using var takenBack = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = first, decision = "remove" });
        var after = await visitor.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(forVisitor.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(waiting!.Select(c => c.Id)).IsEquivalentTo([first, second], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(version).IsNotNull().And.IsNotEmpty();
        await Assert.That(byVisitor.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(approved.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(rejected.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(page).Contains("First waiting.");
        await Assert.That(page).DoesNotContain("Second waiting.");
        await Assert.That(byAuthor.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(takenBack.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(after).DoesNotContain("First waiting.");
    }

    [Test]
    public async Task A_rejected_comment_can_be_approved_and_approved_ones_are_listed_and_removed()
    {
        using var copy = new SiteCopy();
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);
        using var author = Client(site, EditorRole.Author);

        var (changed, _) = await SendAsync(client, site, "Ada", "Rejected by mistake");
        var (kept, _) = await SendAsync(client, site, "Bob", "Approved and listed");
        await Moderate(admin, "reject", changed);
        await Moderate(admin, "approve", kept);

        // The Rejected tab offers Approve; approving publishes it.
        var rejected = await admin.GetStringAsync(new Uri("/admin/comments?tab=rejected", UriKind.Relative));
        await Assert.That(rejected).Contains("Rejected by mistake");
        await Assert.That(rejected).Contains("action=\"/admin/comments/approve\"");
        using var approved = await ModerateOn(admin, "rejected", "approve", changed);
        await Assert.That(approved.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=rejected&done=approved");
        await Assert.That(Stored(site).Single(c => c.Id == changed).Status).IsEqualTo(CommentStatus.Approved);

        // The Approved tab lists both, newest first, with Remove for admins only.
        var list = await admin.GetStringAsync(new Uri("/admin/comments?tab=approved", UriKind.Relative));
        await Assert.That(list).Contains("aria-current=\"page\">Approved <span><span class=\"visually-hidden\">, </span>2</span>");
        await Assert.That(list.IndexOf("Approved and listed", StringComparison.Ordinal)).IsLessThan(list.IndexOf("Rejected by mistake", StringComparison.Ordinal));
        await Assert.That(list).Contains("action=\"/admin/comments/remove\"");
        var authors = await author.GetStringAsync(new Uri("/admin/comments?tab=approved", UriKind.Relative));
        await Assert.That(authors).DoesNotContain("action=\"/admin/comments/remove\"");

        using var removed = await ModerateOn(admin, "approved", "remove", kept);
        await Assert.That(removed.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=approved&done=removed");
        await Assert.That(Stored(site).Single(c => c.Id == kept).Status).IsEqualTo(CommentStatus.Removed);
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);
        await Assert.That(audit.Any(e => e.Action == "comment-removed" && e.Target == $"{PostPath}#{kept}")).IsTrue();
    }

    [Test]
    public async Task Deleting_a_comment_needs_the_confirm_dialog_s_field()
    {
        // Without JavaScript the dialog never asks, so the post comes without its field: the
        // comment stays, and the tab says why (U-67).
        using var copy = new SiteCopy();
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (id, _) = await SendAsync(client, site, "Ada", "Kept until confirmed");
        using var refused = await ModerateOn(admin, "waiting", "delete", id, confirmed: false);
        var after = await admin.GetStringAsync(refused.Headers.Location);

        await Assert.That(refused.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&unconfirmed=1");
        await Assert.That(Stored(site).Any(c => c.Id == id)).IsTrue();
        await Assert.That(after).Contains("Nothing changed: this asks you first");
        await Assert.That(after).Contains("Kept until confirmed");

        using var deleted = await ModerateOn(admin, "waiting", "delete", id);
        await Assert.That(deleted.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=deleted");
        await Assert.That(Stored(site).Any(c => c.Id == id)).IsFalse();
    }

    [Test]
    public async Task Admins_moderate_every_post_and_authors_their_own()
    {
        using var copy = new SiteCopy();
        var own = Path.Combine(copy.Root, "content", "posts", "notes-on-dialing-in-espresso.md");
        await File.WriteAllTextAsync(own, (await File.ReadAllTextAsync(own)).Replace("author: example-author", "author: " + EditorRights.AuthorId("editor@example.com"), StringComparison.Ordinal));
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var author = Client(site, EditorRole.Author);
        using var admin = AdminClient(site);

        var (others, _) = await SendAsync(client, site, "Ada", "On someone else's post");
        var (theirs, _) = await SendAsync(client, site, "Bob", "On the author's post", post: "notes-on-dialing-in-espresso");

        var authorPage = await author.GetStringAsync(new Uri("/admin/comments", UriKind.Relative));
        var adminPage = await admin.GetStringAsync(new Uri("/admin/comments", UriKind.Relative));
        using var forbidden = await Moderate(author, "approve", others);
        using var allowed = await Moderate(author, "approve", theirs, post: "posts/notes-on-dialing-in-espresso.md");

        await Assert.That(authorPage).Contains("On the author&#x27;s post").Or.Contains("On the author's post");
        await Assert.That(authorPage).DoesNotContain("On someone else");
        await Assert.That(adminPage).Contains("On someone else");

        // The menu counts what waits for each, from the comments in memory (F-0225).
        await Assert.That(authorPage).Contains("Comments<span class=\"badge\"><span class=\"visually-hidden\">, </span>1<span");
        await Assert.That(adminPage).Contains("Comments<span class=\"badge\"><span class=\"visually-hidden\">, </span>2<span");
        await Assert.That(forbidden.Headers.Location?.ToString()).IsEqualTo("/admin/forbidden");
        await Assert.That(allowed.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=approved");
        await Assert.That(Stored(site).Single(c => c.Id == others).Status).IsEqualTo(CommentStatus.Pending);
        await Assert.That(Stored(site).Single(c => c.Id == theirs).Status).IsEqualTo(CommentStatus.Approved);

        // The audit says who and which, never what was written.
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(10, CancellationToken.None);
        var entry = audit.First(e => e.Action == "comment-approved");
        await Assert.That(entry.Target).IsEqualTo($"posts/notes-on-dialing-in-espresso.md#{theirs}");
        await Assert.That(audit.Any(e => (e.Target ?? "").Contains("author's post", StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    public async Task The_admin_lists_waiting_comments_and_edits_and_counts_them_in_the_menu()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (approved, token) = await SendAsync(client, site, "Ada", "Published words");
        await Moderate(admin, "approve", approved);
        await Edit(client, site, approved, token, "Edited words");
        await SendAsync(client, site, "Bob", "A new one");

        var page = await admin.GetStringAsync(new Uri("/admin/comments", UriKind.Relative));

        await Assert.That(page).Contains("Published text");
        await Assert.That(page).Contains("Edited words");
        await Assert.That(page).Contains("A new one");
        await Assert.That(page).Contains("Approve the edit");
        await Assert.That(page).Contains("href=\"/admin/comments\" aria-current=\"page\">Comments<span class=\"badge\"><span class=\"visually-hidden\">, </span>2<span class=\"visually-hidden\"> waiting</span>");

        // The published ones have a tab of their own (U-49).
        await Assert.That(page).Contains("href=\"/admin/comments?tab=approved\"");
        await Assert.That(page).Contains("class=\"btn refresh\" href=\"/admin/comments?tab=waiting\"");
    }

    [Test]
    public async Task A_published_comment_an_admin_removes_leaves_a_marker_its_writer_cant_change()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (first, firstToken) = await SendAsync(client, site, "Ada", "Something to remove");
        var (reply, _) = await SendAsync(client, site, "Bob", "> Something to remove\nI saw it.");
        await Moderate(admin, "approve", first);
        await Moderate(admin, "approve", reply);
        using var removed = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id = first, decision = "remove" });
        await Assert.That(removed.StatusCode).IsEqualTo(HttpStatusCode.NoContent);

        using var read = await Own(client, HttpMethod.Get, first, firstToken);
        using var delete = await Own(client, HttpMethod.Delete, first, firstToken);
        using var edit = await Edit(client, site, first, firstToken, "Let me change it");
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        // T-0180: marked as removed by a moderator where a later comment follows; its writer still
        // sees it, but can neither delete nor edit it.
        await Assert.That(Stored(site).Single(c => c.Id == first).Status).IsEqualTo(CommentStatus.Removed);
        await Assert.That(page).Contains("<span class=\"comment-deleted\">This comment was removed by a moderator.</span>");
        await Assert.That(page).DoesNotContain("data-text=\"Something to remove\"");
        await Assert.That(page).Contains("1 comment: read it or write one");
        await Assert.That(await read.Content.ReadAsStringAsync()).Contains("\"status\":\"removed\"");
        await Assert.That(delete.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(edit.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(Stored(site).Single(c => c.Id == first).Text).IsEqualTo("Something to remove");
    }

    [Test]
    public async Task A_removed_comment_can_be_approved_again_until_its_text_is_cleared()
    {
        // F-0333, Q-0017: removing isn't final. The Rejected tab lists it with Approve, which puts
        // it back on its post, until the clean-up clears its text; then approving says why it can't.
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (id, token) = await SendAsync(client, site, "Ada", "Something to restore");
        var (later, _) = await SendAsync(client, site, "Bob", "A later one");
        await Moderate(admin, "approve", id);
        await Moderate(admin, "approve", later);
        using var removed = await ModerateOn(admin, "approved", "remove", id);

        var rejected = await admin.GetStringAsync(new Uri("/admin/comments?tab=rejected", UriKind.Relative));
        await Assert.That(rejected).Contains("Removed ones are listed under Rejected, and admins can approve them again until their text is cleared, after 30 days.");
        await Assert.That(Card(rejected, id)).Contains("action=\"/admin/comments/approve\"");

        using var approved = await ModerateOn(admin, "rejected", "approve", id);
        var after = await admin.GetStringAsync(approved.Headers.Location);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(1, CancellationToken.None);
        using var edit = await Edit(client, site, id, token, "Something restored, then edited");

        await Assert.That(approved.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=rejected&done=approved");
        await Assert.That(after).Contains("<p class=\"notice success\" role=\"status\" data-focus>Approved: it&#x27;s on the post.</p>");
        await Assert.That(page).Contains("data-text=\"Something to restore\"");
        await Assert.That(page).DoesNotContain("<span class=\"comment-deleted\">");
        await Assert.That(audit.Single().Action).IsEqualTo("comment-approved");
        await Assert.That(audit.Single().Target).IsEqualTo($"{PostPath}#{id}");

        // Back on the post, its writer can change it again.
        await Assert.That(edit.StatusCode).IsEqualTo(HttpStatusCode.OK);

        // Removed again, and cleared by the clean-up after its days: nothing left to approve.
        await Moderate(admin, "approve", id);
        using var again = await ModerateOn(admin, "approved", "remove", id);
        var store = site.Services.GetRequiredService<ICommentStore>();
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromDays(CommentCleanUp.RejectedDays + 1));
        using (var cleanUp = new CommentCleanUp(store, clock, Microsoft.Extensions.Logging.Abstractions.NullLogger<CommentCleanUp>.Instance))
        {
            await cleanUp.CleanUpAsync(CancellationToken.None);
        }

        var cleared = Stored(site).Single(c => c.Id == id);
        var listed = await admin.GetStringAsync(new Uri("/admin/comments?tab=rejected", UriKind.Relative));
        using var refused = await Moderate(admin, "approve", id, version: cleared.Stamp);
        var said = await admin.GetStringAsync(refused.Headers.Location);
        using var onThePost = await admin.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post = Post, id, decision = "approve", version = cleared.Stamp });

        await Assert.That(cleared.Text).IsEmpty();
        await Assert.That(Card(listed, id)).DoesNotContain("action=\"/admin/comments/approve\"");
        await Assert.That(refused.Headers.Location?.ToString()).IsEqualTo("/admin/comments?tab=waiting&done=cleared");
        await Assert.That(said).Contains("That removed comment&#x27;s text was cleared 30 days after its removal, so it can&#x27;t be approved again.");
        await Assert.That(onThePost.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(await onThePost.Content.ReadAsStringAsync()).Contains("\"error\":\"text-cleared\"");
        await Assert.That(Stored(site).Single(c => c.Id == id).Status).IsEqualTo(CommentStatus.Removed);
    }

    [Test]
    public async Task Two_comments_by_one_writer_have_buttons_and_tick_boxes_that_tell_them_apart()
    {
        // F-0334: each names the comment's writer and its time, as the list shows it.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (first, _) = await SendAsync(client, site, "Ada", "The first");
        clock.Advance(TimeSpan.FromMinutes(5));
        var (second, _) = await SendAsync(client, site, "Ada", "The second");
        var page = await admin.GetStringAsync(new Uri("/admin/comments", UriKind.Relative));
        var siteSettings = site.Services.GetRequiredService<Weesite.Content.ContentCatalogProvider>().Current.Site;

        foreach (var id in (string[])[first, second])
        {
            var who = $"Ada, {siteSettings.FormatTime(Stored(site).Single(c => c.Id == id).Written, seconds: true)}";
            var card = Card(page, id);
            await Assert.That(card).Contains($"class=\"visually-hidden\">Select the comment by {who}</label>");
            await Assert.That(card).Contains($"Approve<span class=\"visually-hidden\"> ({who})</span>");
            await Assert.That(card).Contains($"Reject<span class=\"visually-hidden\"> ({who})</span>");
            await Assert.That(card).Contains($"Delete<span class=\"visually-hidden\"> ({who})</span>");
        }

        await Assert.That(Card(page, first)).IsNotEqualTo(Card(page, second));
    }

    // One comment's card on the admin's Comments page.
    private static string Card(string page, string id)
    {
        var at = page.IndexOf($"<li class=\"comment-card\" id=\"comment-{id}\"", StringComparison.Ordinal);
        if (at < 0)
        {
            return "";
        }

        var end = page.IndexOf("</li>", at, StringComparison.Ordinal);
        return page[at..end];
    }
}
