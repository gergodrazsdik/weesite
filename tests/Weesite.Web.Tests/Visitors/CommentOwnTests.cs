using System.Net;
using System.Text.Json;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>A writer's own comments: reading, editing and deleting them with their token.</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task Edits_and_deletions_of_ones_own_comments_have_an_hourly_limit()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root, more: b => b.UseSetting("Visitor:CommentChangesPerHour", "2"));
        using var client = site.CreateClient();
        var (id, token) = await SendAsync(client, site, "Ada", "First words");
        var (other, otherToken) = await SendAsync(client, site, "Ada", "Other words");

        using var one = await Edit(client, site, id, token, "Second words");
        using var two = await Edit(client, site, id, token, "Third words");
        using var three = await Edit(client, site, id, token, "Fourth words");
        using var delete = await Own(client, HttpMethod.Delete, other, otherToken);

        await Assert.That(one.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(two.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(three.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await Json(three)).GetProperty("error").GetString()).IsEqualTo("too-many");
        await Assert.That(delete.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(Stored(site).Select(c => c.Text)).IsEquivalentTo(["Third words", "Other words"]);
    }

    [Test]
    public async Task Reading_ones_own_comment_has_a_limit_of_its_own_and_a_malformed_token_is_refused()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root, more: b => b.UseSetting("RateLimits:VisitorReadPerMinute", "2"));
        using var client = site.CreateClient();
        var (id, token) = await SendAsync(client, site, "Ada", "Mine");

        using var first = await Own(client, HttpMethod.Get, id, token);
        using var malformed = await Own(client, HttpMethod.Get, id, "not-a-token");
        using var third = await Own(client, HttpMethod.Get, id, token);
        using var form = await client.GetAsync(new Uri($"/visitor/comments/form?post={Post}", UriKind.Relative));

        await Assert.That(Comment.IsToken(token)).IsTrue();
        await Assert.That(Comment.IsToken("not-a-token")).IsFalse();
        await Assert.That(Comment.IsToken(token[..42] + "!")).IsFalse();
        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(malformed.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(third.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(form.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task An_edit_of_an_approved_comment_waits_while_the_approved_text_stays_public()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (id, token) = await SendAsync(client, site, "Ada", "First words");

        // A pending comment's edit replaces it.
        var replaced = await Json(await Edit(client, site, id, token, "First words, fixed"));
        await Assert.That(replaced.GetProperty("text").GetString()).IsEqualTo("First words, fixed");
        await Assert.That(replaced.GetProperty("pendingText").ValueKind).IsEqualTo(JsonValueKind.Null);

        await Moderate(admin, "approve", id);
        await Assert.That(await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative))).Contains("First words, fixed");

        // An approved one's edit waits beside it.
        var waiting = await Json(await Edit(client, site, id, token, "Second thoughts"));
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        await Assert.That(waiting.GetProperty("text").GetString()).IsEqualTo("First words, fixed");
        await Assert.That(waiting.GetProperty("pendingText").GetString()).IsEqualTo("Second thoughts");
        await Assert.That(page).Contains("First words, fixed");
        await Assert.That(page).DoesNotContain("Second thoughts");

        // Rejecting the edit keeps the approved text; approving the next one shows it.
        await Moderate(admin, "reject", id);
        var afterReject = Stored(site).Single();
        await Assert.That(afterReject.Status).IsEqualTo(CommentStatus.Approved);
        await Assert.That(afterReject.PendingText).IsNull();
        await Assert.That(afterReject.Text).IsEqualTo("First words, fixed");

        await Edit(client, site, id, token, "Third time");
        await Moderate(admin, "approve", id);
        page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        await Assert.That(page).Contains("Third time");
        await Assert.That(page).DoesNotContain("First words, fixed");
        await Assert.That(page).Contains("1 comment: read it or write one");
    }

    [Test]
    public async Task A_writer_deletes_their_comment_at_once_and_a_rejected_one_cant_be_edited()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (approved, approvedToken) = await SendAsync(client, site, "Ada", "Keep me for a while");
        var (rejected, rejectedToken) = await SendAsync(client, site, "Bob", "Not this one");
        await Moderate(admin, "approve", approved);
        await Moderate(admin, "reject", rejected);

        using var notEditable = await Edit(client, site, rejected, rejectedToken, "Again");
        using var wrongToken = await Own(client, HttpMethod.Delete, approved, rejectedToken);
        using var deleted = await Own(client, HttpMethod.Delete, approved, approvedToken);
        using var gone = await Own(client, HttpMethod.Get, approved, approvedToken);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(notEditable.StatusCode).IsEqualTo(HttpStatusCode.Conflict);
        await Assert.That(wrongToken.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(gone.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(page).DoesNotContain("Keep me for a while");

        // A published one leaves a marker, without its name or text; with no comment after it,
        // the post doesn't show it (F-0203).
        var marker = Stored(site).Single(c => c.Id == approved);
        await Assert.That(marker.Status).IsEqualTo(CommentStatus.Deleted);
        await Assert.That(marker.Name).IsEmpty();
        await Assert.That(marker.Text).IsEmpty();
        await Assert.That(marker.TokenHash).IsEmpty();
        await Assert.That(page).DoesNotContain("class=\"comment deleted\"");
        await Assert.That(Stored(site).Select(c => c.Id)).IsEquivalentTo([approved, rejected]);
    }

    [Test]
    public async Task A_deleted_comment_keeps_its_place_before_a_later_one_and_a_waiting_one_goes()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (first, firstToken) = await SendAsync(client, site, "Ada", "The first word");
        var (reply, _) = await SendAsync(client, site, "Bob", "> The first word\nAnd mine.");
        var (waiting, waitingToken) = await SendAsync(client, site, "Cy", "Never published");
        await Moderate(admin, "approve", first);
        await Moderate(admin, "approve", reply);

        using var deleted = await Own(client, HttpMethod.Delete, first, firstToken);
        using var deletedWaiting = await Own(client, HttpMethod.Delete, waiting, waitingToken);
        using var again = await Own(client, HttpMethod.Delete, first, firstToken);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(page).Contains($"<article class=\"comment deleted\" id=\"comment-{first}\" data-comment-id=\"{first}\" data-deleted=\"writer\" data-count=\"1\">");
        await Assert.That(page).Contains("<span class=\"comment-deleted\">This comment was deleted by its writer.</span>");
        await Assert.That(page).DoesNotContain("<span class=\"comment-name\">Ada</span>");
        await Assert.That(page).Contains($"id=\"comment-{reply}\"");
        await Assert.That(page).Contains("1 comment: read it or write one");
        await Assert.That(Stored(site).Select(c => c.Id)).IsEquivalentTo([first, reply]);
    }

    [Test]
    public async Task An_approved_edit_marks_the_comment_edited_and_one_before_publishing_doesnt()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (early, earlyToken) = await SendAsync(client, site, "Ada", "Draft");
        var (later, laterToken) = await SendAsync(client, site, "Bob", "Before");
        var (rejectedEdit, rejectedToken) = await SendAsync(client, site, "Cy", "Stays as it was");

        // Edited before it was published: not marked. Edited after, approved: marked (F-0204).
        await Edit(client, site, early, earlyToken, "Final");
        await Moderate(admin, "approve", early);
        await Moderate(admin, "approve", later);
        await Moderate(admin, "approve", rejectedEdit);
        await Edit(client, site, later, laterToken, "After");
        await Moderate(admin, "approve", later);
        await Edit(client, site, rejectedEdit, rejectedToken, "Changed");
        await Moderate(admin, "reject", rejectedEdit);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(Stored(site).Single(c => c.Id == early).Revised).IsNull();
        await Assert.That(Stored(site).Single(c => c.Id == later).Revised).IsNotNull();
        await Assert.That(Stored(site).Single(c => c.Id == rejectedEdit).Revised).IsNull();
        await Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<span class=\"comment-mark edited\" title=\"Edited ")).IsEqualTo(1);
        await Assert.That(page[page.IndexOf($"id=\"comment-{later}\"", StringComparison.Ordinal)..]).Contains(">edited</span>");
    }
}
