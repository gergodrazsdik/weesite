using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using TUnit.Core.Interfaces;
using TUnit.Playwright;
using Weesite.Web.Visitors;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// Comments in a browser (ADR 0011): sent with a proof of work, waiting for moderation in this
/// browser only, edited and deleted with the token the browser kept, public once approved, and
/// readable without JavaScript, where there's no form. Each test comments on a post of its own.
/// </summary>
[ClassDataSource<CommentSite>(Shared = SharedType.PerClass)]
internal sealed class CommentTests(CommentSite site) : PageTest
{
    private static readonly AxeRunOptions WcagAa = new()
    {
        RunOnly = new RunOnlyOptions { Type = "tag", Values = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22a", "wcag22aa", "best-practice"] },
    };

    [Test]
    public async Task The_site_asks_for_an_easy_proof()
    {
        // F-0243: so the browser's proof of work can't hold up the form (SiteFactory.EasyProof).
        var challenge = await Page.APIRequest.GetAsync(site.At("/visitor/challenge?for=comment"));
        await Assert.That((await challenge.JsonAsync())!.Value.GetProperty("maxNumber").GetRawText()).IsEqualTo(SiteFactory.EasyProof);
    }

    [Test]
    public async Task A_comment_is_sent_waits_for_moderation_and_is_remembered()
    {
        await Page.WatchCspAsync();
        await Page.OpenAsync(site.At("/blog/hello-world"));
        var none = Page.GetByText("No comments yet.");
        await Expect(none).ToBeVisibleAsync();

        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Script Writer");
        await form.GetByLabel("Comment").FillAsync("Sent from a browser, with https://example.com/a in it.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();

        var status = Page.Locator("ws-comments [data-status]");
        await Expect(status).ToHaveTextAsync("Thank you: your comment waits for moderation, and shows here once it's approved.");
        var own = Page.Locator(".own-comments article");
        await Expect(own).ToContainTextAsync("Sent from a browser");
        await Expect(own).ToContainTextAsync("Waits for moderation");
        await Expect(own).ToBeFocusedAsync();
        await Expect(form.GetByLabel("Comment")).ToHaveValueAsync("");

        // "No comments yet" gives way to the comment shown waiting.
        await Expect(none).ToBeHiddenAsync();

        // Stored with a proof of work, waiting, and still shown after a reload.
        var stored = site.Comments.Single(c => c.Name == "Script Writer");
        await Assert.That(stored.Status).IsEqualTo(CommentStatus.Pending);
        await Page.ReopenAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("Sent from a browser");

        var axe = await Page.Locator("#comments").RunAxe(WcagAa);
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
        await Assert.That(await Page.CspViolationsAsync()).IsEmpty();
    }

    [Test]
    public async Task Ten_comments_show_more_open_and_reply_quotes_and_dates_read_relative()
    {
        await Page.OpenAsync(site.At("/blog/why-every-repo-here-has-a-justfile"));
        var items = Page.Locator(".comment-list > li");
        var more = Page.GetByRole(AriaRole.Link, new() { Name = "Show more comments (2 more)" });

        await Expect(items.Locator("article:visible")).ToHaveCountAsync(10);
        await Expect(Page.Locator(".comment-list blockquote")).ToHaveTextAsync("Quoted line");
        await more.ClickAsync();
        await Expect(items.Locator("article:visible")).ToHaveCountAsync(12);
        await Expect(more).ToHaveCountAsync(0);
        await Expect(items.Nth(10).Locator("article")).ToBeFocusedAsync();

        // A date reads "… ago" and shows the exact time when clicked; its name is what it shows (U-19).
        var date = items.Nth(1).Locator("button.time-toggle");
        await Expect(date).ToContainTextAsync("ago");
        await Expect(date).ToHaveAccessibleNameAsync(await date.InnerTextAsync());
        await date.ClickAsync();
        await Expect(date).Not.ToContainTextAsync("ago");
        await Expect(date).ToHaveAttributeAsync("aria-pressed", "true");

        // Reply quotes the comment into the form.
        await items.Nth(0).GetByRole(AriaRole.Button, new() { Name = "Reply to Reader 1" }).ClickAsync();
        var text = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" }).GetByLabel("Comment");
        await Expect(text).ToBeFocusedAsync();
        await Expect(text).ToHaveValueAsync(new Regex("^Reader 1 wrote on .+:\n> > Quoted line\n> My answer\\.\n\n$"));

        var axe = await Page.Locator("#comments").RunAxe(WcagAa);
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task A_reply_to_a_long_comment_with_links_quotes_part_of_it_and_is_taken()
    {
        // F-0250: Reply quoted all of it, so the reply was too long, or had too many links, for
        // text the visitor didn't write.
        await Page.OpenAsync(site.At("/blog/chiseled-net-images-in-practice"));
        await Page.Locator(".comment-list article").GetByRole(AriaRole.Button, new() { Name = "Reply to Long Writer" }).ClickAsync();
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        var text = form.GetByLabel("Comment");
        var quote = await text.InputValueAsync();

        await Assert.That(CommentSite.LongLinked.Length).IsGreaterThan(900);
        await Assert.That(quote.Length).IsLessThan(450);
        await Assert.That(quote).Contains("> Three to read: https://example.com/one https://example.com/two https://example.com/three\n").And.Contains(" …\n\n");

        await text.PressSequentiallyAsync("My answer, with https://example.com/four in it.");
        await form.GetByLabel("Your name").FillAsync("Replying Reader");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();

        await Expect(Page.Locator("ws-comments [data-status]")).ToHaveTextAsync("Thank you: your comment waits for moderation, and shows here once it's approved.");
        await Assert.That(site.Comments.Single(c => c.Name == "Replying Reader").Text).Contains("https://example.com/four");
    }

    [Test]
    public async Task Dates_read_in_the_site_language_on_a_post_in_another()
    {
        // The site is in English; the post is in Hungarian. The dates belong to the page around the
        // post, so they read in English, as its menus and buttons do (docs/languages.md).
        await Page.OpenAsync(site.At("/blog/egy-kagylo-ket-oldala"));
        var date = Page.Locator(".comment-list button.time-toggle");
        await Expect(date).ToHaveTextAsync("3 days ago");

        // Reply's quote becomes part of a comment on the post: it's in the post's language, its
        // words and its date alike (U-16).
        await Page.Locator(".comment-list article").GetByRole(AriaRole.Button, new() { Name = "Reply to Cili Example" }).ClickAsync();
        var text = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" }).GetByLabel("Comment");
        await Expect(text).ToHaveValueAsync(new Regex("^Cili Example írta \\([0-9]{4}\\. [a-zíéáóöőúüű]+ [0-9]{1,2}\\.\\):\n"));
    }

    [Test]
    public async Task Show_more_counts_comments_not_the_markers_of_deleted_ones()
    {
        // F-0206: ten comments show, with the two markers among them, in a row as one line (U-23);
        // Show more opens the rest.
        await Page.OpenAsync(site.At("/blog/hybrid-search-without-a-search-service"));
        var items = Page.Locator(".comment-list > li");
        var more = Page.GetByRole(AriaRole.Link, new() { Name = "Show more comments (2 more)" });

        await Expect(items.Locator("article:not(.deleted):visible")).ToHaveCountAsync(10);
        await Expect(items.Locator("article.deleted:visible")).ToHaveTextAsync("2 comments in a row were deleted by their writers.");
        await more.ClickAsync();
        await Expect(items.Locator("article:not(.deleted):visible")).ToHaveCountAsync(12);
        await Expect(more).ToHaveCountAsync(0);
    }

    [Test]
    public async Task A_link_to_a_comment_behind_show_more_shows_them_all()
    {
        // F-0206: after a comment is published or approved here, the page reloads at it.
        await Page.OpenAsync(site.At($"/blog/hybrid-search-without-a-search-service#comment-{site.LastPagedId}"));
        var last = Page.Locator($"#comment-{site.LastPagedId}");

        await Expect(last).ToBeVisibleAsync();
        await Expect(last).ToBeInViewportAsync();
        await Expect(Page.Locator(".comment-list > li[hidden]")).ToHaveCountAsync(0);
        await Expect(Page.Locator("a[data-show-more]")).ToHaveCountAsync(0);
    }

    [Test]
    public async Task The_name_is_remembered_for_the_next_comment()
    {
        await Page.OpenAsync(site.At("/blog/a-weekend-with-haskell-type-classes"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Remembered Writer");
        await form.GetByLabel("Comment").FillAsync("A first comment.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("A first comment.");

        // A waiting comment shows its quotes as the published ones do (T-0165).
        await form.GetByLabel("Comment").FillAsync("> Quoting someone\nMy reply.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article blockquote").First).ToContainTextAsync("Quoting someone");

        // A quote of a quote nests, as the page shows the published ones.
        await form.GetByLabel("Comment").FillAsync("> Bob wrote:\n> > inner\n> \n> outer\nMine.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        var nested = Page.Locator(".own-comments article").Filter(new() { HasText = "Mine." });
        await Expect(nested.Locator("blockquote blockquote")).ToHaveTextAsync("inner");
        await Expect(nested.Locator(".comment-text > blockquote > p")).ToHaveTextAsync(["Bob wrote:", "outer"]);

        await Page.ReopenAsync();
        await Expect(Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" }).GetByLabel("Your name")).ToHaveValueAsync("Remembered Writer");
    }

    [Test]
    public async Task A_moderator_approves_on_the_post()
    {
        await Page.OpenAsync(site.At("/blog/moving-from-bicep-to-opentofu"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Waiting Writer");
        await form.GetByLabel("Comment").FillAsync("Approve me on the post.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("Approve me on the post.");

        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At("/blog/moving-from-bicep-to-opentofu"));
            var waiting = admin.Locator(".own-comments article.waiting").Filter(new() { HasText = "Approve me on the post." });
            await Expect(waiting).ToContainTextAsync("Waiting for approval");
            await Expect(admin.GetByText("You're signed in: you comment as Test Editor.")).ToBeVisibleAsync();
            await Expect(admin.GetByLabel("Your name")).ToBeHiddenAsync();

            // Their comments are public at once, so the help doesn't say they wait (U-20).
            await Expect(admin.Locator("#comment-text-help")).Not.ToContainTextAsync("approved");

            // Approved, it goes into the list in place, without a reload (U-11), with the focus on it.
            await admin.EvaluateAsync("() => { window.sameDocument = true; }");

            // The buttons say which comment (F-0337): its writer and when, as the Comments page does.
            await Expect(waiting.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex(@"^Reject the comment by Waiting Writer \(\d{4}-\d{2}-\d{2} ") })).ToBeVisibleAsync();
            await waiting.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex(@"^Approve the comment by Waiting Writer \(\d{4}-\d{2}-\d{2} ") }).ClickAsync();
            var published = admin.Locator(".comment-list article").Filter(new() { HasText = "Approve me on the post." });
            await Expect(published).ToBeVisibleAsync();
            await Expect(published).ToBeFocusedAsync();
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Approved.");
            await Expect(waiting).ToHaveCountAsync(0);
            await Expect(published.GetByRole(AriaRole.Button, new() { Name = "Reply to Waiting Writer" })).ToBeVisibleAsync();
            await Expect(published.GetByRole(AriaRole.Button, new() { NameRegex = new System.Text.RegularExpressions.Regex(@"^Remove the comment by Waiting Writer \(\d{4}-\d{2}-\d{2} ") })).ToBeVisibleAsync();
            await Expect(admin.GetByRole(AriaRole.Link, new() { Name = "1 comment: read it or write one" })).ToBeVisibleAsync();
            await Assert.That(await admin.EvaluateAsync<bool>("() => window.sameDocument === true")).IsTrue();
        }
    }

    [Test]
    public async Task A_writer_edits_and_deletes_their_own_comment()
    {
        await Page.OpenAsync(site.At("/blog/notes-on-dialing-in-espresso"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Editing Writer");
        await form.GetByLabel("Comment").FillAsync("First words.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        var own = Page.Locator(".own-comments article");
        await Expect(own).ToContainTextAsync("First words.");

        // A visitor is told their comment waits (U-20).
        await Expect(Page.Locator("#comment-text-help")).ToContainTextAsync("Comments show once they've been read and approved.");

        await own.GetByRole(AriaRole.Button, new() { Name = "Edit" }).ClickAsync();
        var edit = Page.GetByLabel("Your comment", new() { Exact = true });
        await Expect(edit).ToBeFocusedAsync();

        // The box takes the text's place rather than showing it twice (U-21), Cancel before Save (U-01).
        await Expect(own.Locator(":scope > .comment-text")).ToBeHiddenAsync();
        await Expect(own.Locator(".own-edit .own-controls button")).ToHaveTextAsync(["Cancel", "Save"]);

        // An empty text is said in the site's words (U-04).
        await edit.FillAsync("  ");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(own.Locator(".own-edit .notice.error")).ToHaveTextAsync("Write a comment.");

        // An edit's error shows beside it, and the field points at it (F-0213).
        await edit.FillAsync("<a href=\"https://example.com/\">Cheap words.</a>");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        var error = own.Locator(".own-edit .notice.error");
        await Expect(error).ToContainTextAsync("Write plain text");
        await Expect(edit).ToBeFocusedAsync();
        await Expect(edit).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(edit).ToHaveAttributeAsync("aria-describedby", (await error.GetAttributeAsync("id"))!);

        await edit.FillAsync("Better words.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(Page.Locator("ws-comments [data-status]")).ToHaveTextAsync("Saved. The change waits for moderation.");
        await Expect(own).ToContainTextAsync("Better words.");
        await Expect(own.Locator(".comment-text")).ToHaveCountAsync(1);
        await Assert.That(site.Comments.Single(c => c.Name == "Editing Writer").Text).IsEqualTo("Better words.");

        // Saved, the focus is back on the comment's own buttons, not lost to the page (F-0213).
        await Expect(own.GetByRole(AriaRole.Button, new() { Name = "Edit" })).ToBeFocusedAsync();

        // Cancel first (U-01), and it puts Delete back, with the focus on it (F-0213).
        var delete = own.GetByRole(AriaRole.Button, new() { Name = "Delete" });
        await delete.ClickAsync();
        await Expect(own.Locator(".own-controls button")).ToHaveTextAsync(["Cancel", "Delete for good"]);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();
        await Expect(delete).ToBeFocusedAsync();

        await delete.ClickAsync();
        var really = Page.GetByRole(AriaRole.Button, new() { Name = "Delete for good" });
        await Expect(really).ToBeFocusedAsync();
        await really.ClickAsync();
        await Expect(Page.Locator("ws-comments [data-status]")).ToHaveTextAsync("Your comment was deleted.");
        await Expect(own).ToHaveCountAsync(0);
        await Assert.That(site.Comments.Where(c => c.Name == "Editing Writer")).IsEmpty();
    }

    [Test]
    public async Task A_double_click_on_save_or_delete_for_good_sends_once()
    {
        // F-0326: both clicks were sent, and each redrew the writer's own comments, which then
        // showed twice. The button is busy while its request is out, and an older redraw gives way.
        var sent = new System.Collections.Concurrent.ConcurrentQueue<string>();
        Page.Request += (_, request) =>
        {
            if (request.Method is "PUT" or "DELETE" && request.Url.Contains("/visitor/comments/", StringComparison.Ordinal))
            {
                sent.Enqueue(request.Method);
            }
        };
        await Page.OpenAsync(site.At("/blog/azure-container-apps-on-a-hobby-budget"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        var own = Page.Locator(".own-comments article");
        await form.GetByLabel("Your name").FillAsync("Double Clicker");
        await form.GetByLabel("Comment").FillAsync("The one to keep.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(own).ToContainTextAsync("The one to keep.");
        await form.GetByLabel("Comment").FillAsync("The one to delete.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(own).ToHaveCountAsync(2);

        var status = Page.Locator("ws-comments [data-status]");
        await own.Filter(new() { HasText = "The one to keep." }).GetByRole(AriaRole.Button, new() { Name = "Edit your comment" }).ClickAsync();
        await Page.GetByLabel("Your comment", new() { Exact = true }).FillAsync("Kept, and changed once.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).DblClickAsync();
        await Expect(status).ToHaveTextAsync("Saved. The change waits for moderation.");
        await Expect(own).ToHaveCountAsync(2);
        await Expect(own.Filter(new() { HasText = "Kept, and changed once." })).ToHaveCountAsync(1);

        var gone = own.Filter(new() { HasText = "The one to delete." });
        await gone.GetByRole(AriaRole.Button, new() { Name = "Delete your comment" }).ClickAsync();
        await gone.GetByRole(AriaRole.Button, new() { Name = "Delete for good" }).DblClickAsync();
        await Expect(status).ToHaveTextAsync("Your comment was deleted.");
        await Expect(own).ToHaveCountAsync(1);
        await Expect(own).ToContainTextAsync("Kept, and changed once.");
        await Expect(own.GetByRole(AriaRole.Button, new() { Name = "Edit your comment" })).ToHaveCountAsync(1);
        await Assert.That(sent.ToArray()).IsEquivalentTo(["PUT", "DELETE"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_comment_approved_once_the_post_is_closed_gets_no_reply()
    {
        // F-0327: the page shows the comments, but the server now says the post takes no more (it
        // closed since the page was made): approving a waiting comment gave it Reply, with no form
        // to reply in.
        var now = DateTimeOffset.UtcNow;
        await site.Store.SaveAsync(new Comment(Comment.NewId(now), "posts/encrypting-opentofu-state-with-key-vault.md", "Late Writer", "Sent before the post closed.", null, CommentStatus.Pending, now, null, null, "sample"), CancellationToken.None);

        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.RouteAsync("**/visitor/comments/form*", route => route.FulfillAsync(new() { Status = 200, ContentType = "application/json", Body = """{"open":false,"token":null}""" }));
            await admin.OpenAsync(site.At("/blog/encrypting-opentofu-state-with-key-vault"));
            var waiting = admin.Locator("ws-comments article.waiting").Filter(new() { HasText = "Sent before the post closed." });
            await waiting.GetByRole(AriaRole.Button, new() { Name = "Approve" }).ClickAsync();

            var published = admin.Locator(".comment-list article").Filter(new() { HasText = "Sent before the post closed." });
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Approved.");
            await Expect(published).ToBeVisibleAsync();
            await Expect(published.GetByRole(AriaRole.Button, new() { Name = "Remove" })).ToBeVisibleAsync();
            await Expect(published.GetByRole(AriaRole.Button, new() { Name = "Reply to Late Writer" })).ToHaveCountAsync(0);
        }
    }

    [Test]
    public async Task An_approved_comment_is_public_and_its_writer_can_still_change_it()
    {
        await Page.OpenAsync(site.At("/blog/walking-the-south-coast-of-crete"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Approved Writer");
        await form.GetByLabel("Comment").FillAsync("Lovely photos.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("Lovely photos.");
        // Its exact time, as the script shows it from the server's answer (F-0336).
        var added = await Page.Locator(".own-comments article .time-toggle").GetAttributeAsync("title");

        // An admin approves it in the admin.
        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At("/admin/comments"));
            var card = admin.Locator(".comment-card").Filter(new() { HasText = "Lovely photos." });
            await card.GetByRole(AriaRole.Button, new() { Name = "Approve (Approved Writer, " }).ClickAsync();
            await Expect(admin.GetByText("Approved: it's on the post.")).ToBeVisibleAsync();
            // The page starts where it says what happened, as the editor's notices do (F-0334).
            await Expect(admin.GetByText("Approved: it's on the post.")).ToBeFocusedAsync();
        }

        await Page.ReopenAsync();
        var published = Page.Locator(".comment-list article").Filter(new() { HasText = "Lovely photos." });
        await Expect(published).ToContainTextAsync("Approved Writer");
        await Expect(Page.Locator(".own-comments article")).ToHaveCountAsync(0);
        await Expect(published.GetByRole(AriaRole.Button, new() { Name = "Edit" })).ToBeVisibleAsync();

        // "your comment" is a mark like the others, and the time comes last (F-0204).
        await Expect(published.Locator(".comment-meta .comment-mark.own-label")).ToHaveTextAsync("your comment");
        await Expect(published.Locator(".comment-meta > :last-child")).ToHaveClassAsync("time-toggle");

        // The script showed the time as the server renders it: in the site's format, not the
        // browser's locale (F-0336).
        var rendered = await published.Locator(".time-toggle").GetAttributeAsync("title");
        await Assert.That(added).IsEqualTo(rendered);

        // Your own comment has Reply too, in the same row as Edit and Delete, first (U-22); Edit
        // and Delete say which comment, by its time (F-0334).
        await Expect(published.Locator("[data-actions] button")).ToHaveCountAsync(3);
        var actions = await published.Locator("[data-actions] button").EvaluateAllAsync<string[]>("buttons => buttons.map(b => b.getAttribute('aria-label'))");
        await Assert.That(actions).IsEquivalentTo(["Reply to Approved Writer", $"Edit your comment from {rendered}", $"Delete your comment from {rendered}"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "1 comment: read it or write one" })).ToBeVisibleAsync();

        // An edit waits in the published comment for a moderator, not as a comment of its own (F-0200).
        await published.GetByRole(AriaRole.Button, new() { Name = "Edit" }).ClickAsync();
        await Page.GetByLabel("Your comment", new() { Exact = true }).FillAsync("Lovely photos, and the map too.");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Expect(Page.Locator("ws-comments [data-status]")).ToContainTextAsync("Saved");

        var moderator = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (moderator)
        {
            var admin = await moderator.NewPageAsync();
            await admin.OpenAsync(site.At("/blog/walking-the-south-coast-of-crete"));
            var comment = admin.Locator(".comment-list article").Filter(new() { HasText = "Approved Writer" });
            var change = comment.Locator(".comment-edit");
            await Expect(change).ToContainTextAsync("Edit waiting for approval:");
            await Expect(change.Locator(".comment-text")).ToHaveTextAsync("Lovely photos, and the map too.");
            await Expect(comment.Locator(":scope > .comment-text")).ToHaveTextAsync("Lovely photos.");
            await Expect(admin.Locator(".own-comments article")).ToHaveCountAsync(0);

            await change.GetByRole(AriaRole.Button, new() { Name = "Reject the edit" }).ClickAsync();
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Edit rejected: the published text stays.");
            await Expect(change).ToHaveCountAsync(0);
            await Expect(comment).ToContainTextAsync("Lovely photos.");
        }
    }

    [Test]
    public async Task A_deleted_comment_leaves_a_marker_where_a_reply_follows_it()
    {
        // F-0203: the writer takes back a published comment that a reply follows.
        const string Post = "/blog/testing-blazor-ssr-with-tunit-and-playwright";
        await Page.OpenAsync(site.At(Post));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Second Thoughts");
        await form.GetByLabel("Comment").FillAsync("I'll take this back.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("I'll take this back.");

        // An admin approves it on the post and replies, public at once.
        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At(Post));
            var waiting = admin.Locator(".own-comments article.waiting").Filter(new() { HasText = "I'll take this back." });
            await waiting.GetByRole(AriaRole.Button, new() { Name = "Approve" }).ClickAsync();
            await Expect(admin.Locator(".comment-list article").Filter(new() { HasText = "I'll take this back." })).ToBeVisibleAsync();
            await admin.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" }).GetByLabel("Comment").FillAsync("A reply after it.");
            await admin.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
            var reply = admin.Locator(".comment-list article").Filter(new() { HasText = "A reply after it." });
            await Expect(reply).ToBeVisibleAsync();

            // A moderator's edit of their published comment applies at once, and marks it edited
            // (F-0204), in place, from the server's answer rather than a reload (U-12).
            await admin.EvaluateAsync("() => { window.sameDocument = true; }");
            await reply.GetByRole(AriaRole.Button, new() { Name = "Edit your comment" }).ClickAsync();
            await admin.GetByLabel("Your comment", new() { Exact = true }).FillAsync("A reply after it, edited.");
            await admin.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
            var editedHere = admin.Locator(".comment-list article").Filter(new() { HasText = "A reply after it, edited." });
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Saved: the change is published.");
            await Expect(editedHere.Locator(".comment-mark.edited")).ToHaveTextAsync("edited");
            // Its time as the site shows times, not the browser's (F-0337).
            await Expect(editedHere.Locator(".comment-mark.edited")).ToHaveAttributeAsync("title", new System.Text.RegularExpressions.Regex(@"^Edited \d{4}-\d{2}-\d{2} \d{1,2}:\d{2}"));
            await Expect(editedHere.Locator(".comment-text")).ToHaveCountAsync(1);
            await Expect(editedHere.GetByRole(AriaRole.Button, new() { Name = "Edit your comment" })).ToBeFocusedAsync();
            await Assert.That(await admin.EvaluateAsync<bool>("() => window.sameDocument === true")).IsTrue();
        }

        await Page.ReopenAsync();
        var edited = Page.Locator(".comment-list article").Filter(new() { HasText = "A reply after it, edited." });
        await Expect(edited.Locator(".comment-mark.edited")).ToHaveTextAsync("edited");
        await Expect(Page.Locator(".comment-list .comment-mark.edited")).ToHaveCountAsync(1);
        var mine = Page.Locator(".comment-list article.own");
        await Expect(mine).ToContainTextAsync("I'll take this back.");
        var id = await mine.GetAttributeAsync("id");
        await mine.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
        await Page.GetByRole(AriaRole.Button, new() { Name = "Delete for good" }).ClickAsync();
        await Expect(Page.Locator("ws-comments [data-status]")).ToHaveTextAsync("Your comment was deleted.");

        // The count beside React follows, in place (U-14).
        await Expect(Page.Locator("a[data-comment-jump]")).ToHaveAccessibleNameAsync("1 comment: read it or write one");
        await Expect(Page.Locator("a[data-comment-jump]")).ToHaveTextAsync("1");

        // In place, and after a reload: the marker, without the name or the text; the reply stays.
        var marker = Page.Locator($"#{id}");
        await Expect(marker).ToHaveClassAsync("comment deleted");
        await Expect(marker).ToContainTextAsync("This comment was deleted by its writer.");
        await Expect(marker).Not.ToContainTextAsync("Second Thoughts");
        await Page.ReopenAsync();
        await Expect(marker).ToContainTextAsync("This comment was deleted by its writer.");
        await Expect(marker.GetByRole(AriaRole.Button, new() { NameRegex = new Regex("^Reply") })).ToHaveCountAsync(0);
        await Expect(edited).ToBeVisibleAsync();
        await Expect(Page.Locator(".own-comments article")).ToHaveCountAsync(0);
        var axe = await Page.Locator("#comments").RunAxe(WcagAa);
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task A_published_comment_a_moderator_removes_leaves_a_marker()
    {
        // T-0180: the admin removes a published comment on the post (F-0210); a reply follows it.
        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At("/blog/forms-that-work-without-javascript"));
            var removable = admin.Locator(".comment-list article").Filter(new() { HasText = "Something to remove." });
            var id = await removable.GetAttributeAsync("id");
            await removable.GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Removed from the post.");

            var marker = admin.Locator($"#{id}");
            await Expect(marker).ToHaveClassAsync("comment deleted");
            await Expect(marker).ToHaveTextAsync(new Regex("^This comment was removed by a moderator\\."));
            await Expect(admin.Locator(".comment-list article").Filter(new() { HasText = "A reply that stays." })).ToBeVisibleAsync();
        }

        await Page.OpenAsync(site.At("/blog/forms-that-work-without-javascript"));
        await Expect(Page.Locator(".comment-list article.deleted")).ToContainTextAsync("This comment was removed by a moderator.");
        await Expect(Page.Locator(".comment-list")).Not.ToContainTextAsync("Removable Writer");
    }

    [Test]
    public async Task Without_javascript_comments_read_and_there_is_no_form()
    {
        await using var context = await Browser.NewOwnContextAsync(new() { JavaScriptEnabled = false });
        var page = await context.NewPageAsync();
        await page.OpenAsync(site.At("/blog/notes-on-static-rendering"));

        await Expect(page.GetByRole(AriaRole.Heading, new() { Name = "Comments", Exact = true })).ToBeVisibleAsync();
        // No form without JavaScript, so the count offers only to read them (F-0246).
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "2 comments: read them", Exact = true })).ToBeVisibleAsync();
        await Expect(page.Locator(".comment-list")).ToContainTextAsync("The search was the hard part.");
        await Expect(page.GetByRole(AriaRole.Link, new() { Name = "https://example.com/static-notes" })).ToHaveAttributeAsync("rel", "ugc nofollow noopener");
        await Expect(page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" })).ToHaveCountAsync(0);
        await Expect(page.GetByLabel("Your name")).Not.ToBeVisibleAsync();
    }

    [Test]
    public async Task The_honeypot_is_out_of_the_tab_order_and_the_accessibility_tree()
    {
        await Page.OpenAsync(site.At("/blog/hello-world"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await Expect(form).ToBeVisibleAsync();

        await Expect(Page.GetByLabel("Leave this empty")).Not.ToBeVisibleAsync();
        await Expect(form.GetByRole(AriaRole.Textbox)).ToHaveCountAsync(2);
    }

    [Test]
    public async Task A_moderators_own_delete_leaves_what_waits_for_them()
    {
        // F-0211: a visitor's comment and a published one's edit wait; the admin deletes their own.
        const string Post = "/blog/lighthouses-and-long-exposures";
        await Page.OpenAsync(site.At(Post));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Patient Visitor");
        await form.GetByLabel("Comment").FillAsync("Waiting while the admin tidies up.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("Waiting while the admin tidies up.");

        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At(Post));
            await admin.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" }).GetByLabel("Comment").FillAsync("Mine, to delete.");
            await admin.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
            var mine = admin.Locator(".comment-list article.own").Filter(new() { HasText = "Mine, to delete." });
            await Expect(mine).ToBeVisibleAsync();
            var waiting = admin.Locator(".own-comments article.waiting").Filter(new() { HasText = "Waiting while the admin tidies up." });
            var change = admin.Locator(".comment-list .comment-edit").Filter(new() { HasText = "An edit for the admin." });
            await Expect(waiting).ToBeVisibleAsync();
            await Expect(change).ToBeVisibleAsync();

            await mine.GetByRole(AriaRole.Button, new() { Name = "Delete" }).ClickAsync();
            await admin.GetByRole(AriaRole.Button, new() { Name = "Delete for good" }).ClickAsync();
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Your comment was deleted.");

            await Expect(waiting.GetByRole(AriaRole.Button, new() { Name = "Approve" })).ToBeVisibleAsync();
            await Expect(change.GetByRole(AriaRole.Button, new() { Name = "Approve the edit" })).ToBeVisibleAsync();
            await Expect(change.GetByRole(AriaRole.Button, new() { Name = "Reject the edit" })).ToBeVisibleAsync();
        }
    }

    [Test]
    public async Task Show_more_opens_a_marker_only_with_the_comment_after_it()
    {
        // F-0212: twenty-one comments, a deleted one's marker before the last; ten at a time.
        await Page.OpenAsync(site.At("/blog/small-things-the-audio-plug"));
        var items = Page.Locator(".comment-list > li");
        await Expect(items.Locator("article:not(.deleted):visible")).ToHaveCountAsync(10);

        await Page.GetByRole(AriaRole.Link, new() { Name = "Show more comments (11 more)" }).ClickAsync();
        await Expect(items.Locator("article:not(.deleted):visible")).ToHaveCountAsync(20);
        await Expect(items.Locator("article.deleted:visible")).ToHaveCountAsync(0);

        await Page.GetByRole(AriaRole.Link, new() { Name = "Show more comments (1 more)" }).ClickAsync();
        await Expect(items.Locator("article:not(.deleted):visible")).ToHaveCountAsync(21);
        await Expect(items.Locator("article.deleted:visible")).ToHaveCountAsync(1);
        await Expect(items.Nth(20).Locator("article")).ToBeFocusedAsync();
    }

    [Test]
    [NotInParallel]
    public async Task An_approved_comment_not_on_the_page_yet_says_it_shows_shortly()
    {
        // F-0213: approved elsewhere (another replica), before this one reloads its comments.
        await Page.OpenAsync(site.At("/blog/one-espresso-one-task"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await form.GetByLabel("Your name").FillAsync("Soon Published");
        await form.GetByLabel("Comment").FillAsync("Approved on another server.");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(Page.Locator(".own-comments article")).ToContainTextAsync("Approved on another server.");

        var sent = site.Comments.Single(c => c.Name == "Soon Published");
        await site.Store.SaveAsync(sent with { Status = CommentStatus.Approved, Moderated = DateTimeOffset.UtcNow }, CancellationToken.None);
        await Page.ReopenAsync();

        var own = Page.Locator(".own-comments article").Filter(new() { HasText = "Approved on another server." });
        await Expect(own).ToContainTextAsync("Published: it shows on the post shortly.");
        await Expect(own).Not.ToHaveClassAsync(new Regex("\\bwaiting\\b"));
        await Expect(own).Not.ToContainTextAsync("Waits for moderation");
    }

    [Test]
    public async Task A_comment_published_at_once_shows_in_place_behind_show_more()
    {
        // U-11: the page reloaded after a comment published at once, and another replica could answer
        // without it; now it goes into the list from the server's answer, in its place by ID, where
        // the server would put it (before the one dated tomorrow), Show more opens up to it, and the
        // focus is on it.
        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At("/blog/theming-with-light-dark-and-cascade-layers"));
            var jump = admin.Locator("a[data-comment-jump]");
            await Expect(jump).ToHaveAccessibleNameAsync("13 comments: read them or write one");
            await Expect(admin.GetByRole(AriaRole.Link, new() { Name = "Show more comments (3 more)" })).ToBeVisibleAsync();
            await admin.EvaluateAsync("() => { window.sameDocument = true; }");

            var form = admin.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
            await form.GetByLabel("Comment").FillAsync("Published at once, see https://example.com/theming.");
            await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();

            var published = admin.Locator(".comment-list article").Filter(new() { HasText = "Published at once" });
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Thank you: your comment is published.");
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveClassAsync("comment-status notice success");
            await Expect(published).ToBeFocusedAsync();
            await Expect(published).ToBeInViewportAsync();
            var ids = await admin.Locator(".comment-list > li > article").EvaluateAllAsync<string[]>("articles => articles.map((a) => a.dataset.commentId)");
            var mine = await published.GetAttributeAsync("data-comment-id");
            await Assert.That(ids).IsEquivalentTo(ids.Order(StringComparer.Ordinal).ToArray(), TUnit.Assertions.Enums.CollectionOrdering.Matching);
            await Assert.That(ids.Length).IsEqualTo(14);
            await Assert.That(ids[^2]).IsEqualTo(mine);
            // Opened up to it: the one after it still waits behind Show more.
            await Expect(admin.Locator(".comment-list > li[hidden]")).ToHaveCountAsync(1);
            await Expect(admin.Locator(".comment-list > li[hidden]")).ToContainTextAsync("Theming comment from tomorrow.");
            await Expect(admin.GetByRole(AriaRole.Link, new() { Name = "Show more comments (1 more)" })).ToBeVisibleAsync();
            await Expect(published.GetByRole(AriaRole.Link, new() { Name = "https://example.com/theming" })).ToHaveAttributeAsync("rel", "ugc nofollow noopener");
            await Expect(published.Locator(".comment-mark.own-label")).ToHaveTextAsync("your comment");
            await Expect(published.GetByRole(AriaRole.Button, new() { Name = "Reply to Test Editor" })).ToBeVisibleAsync();
            await Expect(jump).ToHaveAccessibleNameAsync("14 comments: read them or write one");
            await Expect(jump).ToHaveTextAsync("14");
            await Assert.That(await admin.EvaluateAsync<bool>("() => window.sameDocument === true")).IsTrue();
        }
    }

    [Test]
    public async Task Removed_comments_in_a_row_take_one_line_and_the_count_follows()
    {
        // U-23: an admin removes the comment before another one removed; the two markers become one
        // line. U-14: the count beside React follows in place.
        var context = await Browser.NewOwnContextAsync(new() { ExtraHTTPHeaders = new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } });
        await using (context)
        {
            var admin = await context.NewPageAsync();
            await admin.OpenAsync(site.At("/blog/toml-yaml-and-the-configs-in-between"));
            var jump = admin.Locator("a[data-comment-jump]");
            await Expect(jump).ToHaveAccessibleNameAsync("2 comments: read them or write one");

            await admin.Locator(".comment-list article").Filter(new() { HasText = "Remove me too." }).GetByRole(AriaRole.Button, new() { Name = "Remove" }).ClickAsync();
            await Expect(admin.Locator("ws-comments [data-status]")).ToHaveTextAsync("Removed from the post.");

            var markers = admin.Locator(".comment-list article.deleted");
            await Expect(markers).ToHaveCountAsync(1);
            await Expect(markers).ToHaveTextAsync("2 comments in a row were removed by a moderator.");
            await Expect(admin.Locator(".comment-list article").Filter(new() { HasText = "Stays after them." })).ToBeVisibleAsync();
            await Expect(jump).ToHaveAccessibleNameAsync("1 comment: read it or write one");
        }

        // The server shows them the same way.
        await Page.OpenAsync(site.At("/blog/toml-yaml-and-the-configs-in-between"));
        await Expect(Page.Locator(".comment-list article.deleted")).ToHaveTextAsync("2 comments in a row were removed by a moderator.");
    }

    [Test]
    public async Task The_forms_errors_are_beside_their_fields_and_linked_from_above()
    {
        // U-15, U-04: the site's own messages, not the browser's, beside each field and pointed at by
        // it, and above the form with "Go to the field"; the focus on the first.
        await Page.OpenAsync(site.At("/blog/a-small-rego-baseline-for-infrastructure"));
        var form = Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
        await Expect(form).ToHaveAttributeAsync("novalidate", "");
        var name = form.GetByLabel("Your name");
        var text = form.GetByLabel("Comment");

        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(name).ToBeFocusedAsync();
        await Expect(name).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(name).ToHaveAccessibleDescriptionAsync("Enter your name.");
        await Expect(text).ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(text).ToHaveAccessibleDescriptionAsync(new Regex("^Write a comment\\. Plain text"));
        var summary = form.Locator("[data-error]");
        await Expect(summary).ToContainTextAsync("Enter your name.");
        await Expect(summary).ToContainTextAsync("Write a comment.");
        await summary.GetByRole(AriaRole.Link, new() { Name = "Go to the field" }).Last.ClickAsync();
        await Expect(text).ToBeFocusedAsync();

        // The server's refusal goes beside its field too; the other field's error goes.
        await name.FillAsync("Error Writer");
        await text.FillAsync("<a href=\"https://example.com/\">Cheap words.</a>");
        await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
        await Expect(text).ToBeFocusedAsync();
        await Expect(text).ToHaveAccessibleDescriptionAsync(new Regex("^Write plain text"));
        await Expect(name).Not.ToHaveAttributeAsync("aria-invalid", "true");
        await Expect(form.Locator("#comment-name-error")).ToBeHiddenAsync();
        await Expect(summary.GetByRole(AriaRole.Link, new() { Name = "Go to the field" })).ToHaveCountAsync(1);

        var axe = await Page.Locator("#comments").RunAxe(WcagAa);
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
    }

    [Test]
    public async Task Screenshots_of_comments()
    {
        // The UI review's states (T-0177): one's own published comment with Reply, Edit and Delete
        // in the row the others' Reply is in, markers in a row as one line, the form's errors, and
        // a comment being edited. Light and dark, 390 and 1280 px, into artifacts/screens/.
        const string Post = "/blog/reviewing-opentofu-plans-in-pull-requests";
        var output = Weesite.Tests.RepoPaths.Artifacts("screens");
        Directory.CreateDirectory(output);
        string? kept = null;
        foreach (var width in new[] { 390, 1280 })
        {
            foreach (var (scheme, label) in new[] { (ColorScheme.Light, "light"), (ColorScheme.Dark, "dark") })
            {
                await using var context = await Browser.NewOwnContextAsync(new() { ViewportSize = new() { Width = width, Height = 900 }, ColorScheme = scheme });
                var page = await context.NewPageAsync();
                await page.OpenAsync(site.At(Post));
                var form = page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" });
                if (kept is null)
                {
                    // Sent once, then published as another replica would; the other screenshots keep its token.
                    await form.GetByLabel("Your name").FillAsync("Screenshot Writer");
                    await form.GetByLabel("Comment").FillAsync("> Plans in pull requests\nMine, published, with its own buttons.");
                    await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
                    await Expect(page.Locator(".own-comments article")).ToBeVisibleAsync();
                    var sent = site.Comments.Single(c => c.Name == "Screenshot Writer");
                    await site.Store.SaveAsync(sent with { Status = CommentStatus.Approved, Moderated = DateTimeOffset.UtcNow }, CancellationToken.None);
                    await site.Catalog.RefreshAsync(CancellationToken.None);
                    kept = await page.EvaluateAsync<string>("() => localStorage.getItem('weesite:comments')");
                }
                else
                {
                    await page.EvaluateAsync("value => localStorage.setItem('weesite:comments', value)", kept);
                }

                await page.ReopenAsync();
                var mine = page.Locator(".comment-list article.own");
                await Expect(mine.GetByRole(AriaRole.Button, new() { Name = "Delete" })).ToBeVisibleAsync();
                var list = page.Locator(".comment-list");
                await list.ScrollIntoViewIfNeededAsync();
                await page.ScreenshotAsync(new() { Path = Path.Combine(output, $"comments-{width}-{label}.png"), FullPage = true, Clip = await ClipAsync(page, list, width) });

                await mine.GetByRole(AriaRole.Button, new() { Name = "Edit your comment" }).ClickAsync();
                await page.ScreenshotAsync(new() { Path = Path.Combine(output, $"comments-editing-{width}-{label}.png"), FullPage = true, Clip = await ClipAsync(page, mine, width) });
                await page.GetByRole(AriaRole.Button, new() { Name = "Cancel" }).ClickAsync();

                await form.GetByLabel("Your name").FillAsync("");
                await form.GetByRole(AriaRole.Button, new() { Name = "Send comment" }).ClickAsync();
                await Expect(form.Locator("[data-error]")).ToBeVisibleAsync();
                await page.ScreenshotAsync(new() { Path = Path.Combine(output, $"comments-errors-{width}-{label}.png"), FullPage = true, Clip = await ClipAsync(page, form, width) });
            }
        }
    }

    // An element and a little around it, in the page's coordinates.
    private static async Task<Clip> ClipAsync(IPage page, ILocator element, int width)
    {
        var box = (await element.BoundingBoxAsync())!;
        var scroll = await page.EvaluateAsync<float>("() => window.scrollY");
        return new Clip { X = 0, Y = Math.Max(0, box.Y + scroll - 60), Width = width, Height = box.Height + 120 };
    }

    [Test]
    public async Task A_malformed_address_leaves_the_comments_working()
    {
        // F-0213: a stray % after # can't be decoded; the form still shows.
        await Page.OpenAsync(site.At("/blog/hello-world#comment-%E0%A4%A"));
        await Expect(Page.GetByRole(AriaRole.Form, new() { Name = "Leave a comment" })).ToBeVisibleAsync();
    }
}

/// <summary>The sample site with comments' minimum time off and high hourly and per-minute limits,
/// so a browser may send at once and often, and the tests together stay under them. Comments reload
/// only after this site's own changes, as if a change stored directly came from another replica.</summary>
[SuppressMessage("Performance", "CA1812", Justification = "Created by TUnit's ClassDataSource.")]
internal sealed class CommentSite : IAsyncInitializer, IAsyncDisposable
{
    private readonly SiteFactory _factory = new(new Dictionary<string, string>
    {
        ["Visitor:MinimumSeconds"] = "0",
        ["Visitor:ProofMaxNumber"] = SiteFactory.EasyProof,
        ["Visitor:CommentsPerHour"] = "100",
        ["RateLimits:VisitorPerMinute"] = "600",
        ["Content:ReloadSeconds"] = "0",
    });

    /// <summary>Gets the comments' store, for a change made as another replica would.</summary>
    public ICommentStore Store => _factory.Services.GetRequiredService<ICommentStore>();

    /// <summary>Gets the approved comments in memory, to reload after a change made in the store.</summary>
    public CommentCatalog Catalog => _factory.Services.GetRequiredService<CommentCatalog>();

    /// <summary>Gets the address the app listens on.</summary>
    public Uri BaseAddress { get; private set; } = null!;

    /// <summary>Gets the ID of the last comment on the paging post, behind Show more.</summary>
    public string LastPagedId { get; private set; } = "";

    /// <summary>Gets every comment kept so far.</summary>
    public IReadOnlyList<Comment> Comments =>
        _factory.Services.GetRequiredService<ICommentStore>().ListAsync(CancellationToken.None).GetAwaiter().GetResult();

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        BaseAddress = await _factory.StartAsync();

        // Two published comments to read, one of them with a link.
        var store = _factory.Services.GetRequiredService<ICommentStore>();
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-2)), "posts/notes-on-static-rendering.md", "Ada Example", "Static pages are quick. The search was the hard part.", null, CommentStatus.Approved, now.AddDays(-2), null, now, "sample"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-1)), "posts/notes-on-static-rendering.md", "Bob Example", "See https://example.com/static-notes for more.", null, CommentStatus.Approved, now.AddDays(-1), null, now, "sample"), CancellationToken.None);

        // Twelve comments and two markers of deleted ones on another post, for paging (F-0206).
        for (var i = 1; i <= 14; i++)
        {
            var at = now.AddDays(-20).AddHours(i);
            var deleted = i is 2 or 3;
            var id = Comment.NewId(at);
            await store.SaveAsync(new Comment(id, "posts/hybrid-search-without-a-search-service.md", deleted ? "" : $"Pager {i}", deleted ? "" : $"Paged comment {i}.", null, deleted ? CommentStatus.Deleted : CommentStatus.Approved, at, null, now, deleted ? "" : "sample"), CancellationToken.None);
            LastPagedId = id;
        }

        // Two on another post, for a moderator removing the first (T-0180).
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-2)), "posts/forms-that-work-without-javascript.md", "Removable Writer", "Something to remove.", null, CommentStatus.Approved, now.AddDays(-2), null, now, "sample"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-1)), "posts/forms-that-work-without-javascript.md", "Later Reader", "A reply that stays.", null, CommentStatus.Approved, now.AddDays(-1), null, now, "sample"), CancellationToken.None);

        // One on a post in Hungarian, for the dates' language.
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-3)), "posts/egy-kagylo-ket-oldala.md", "Cili Example", "Szép kagyló.", null, CommentStatus.Approved, now.AddDays(-3), null, now, "sample"), CancellationToken.None);

        // Twelve on another post, for Show more, Reply and the dates (T-0161).
        for (var i = 1; i <= 12; i++)
        {
            var at = now.AddDays(-30).AddHours(i);
            var text = i == 1 ? "> Quoted line\nMy answer." : $"Comment number {i}.";
            await store.SaveAsync(new Comment(Comment.NewId(at), "posts/why-every-repo-here-has-a-justfile.md", $"Reader {i}", text, null, CommentStatus.Approved, at, null, now, "sample"), CancellationToken.None);
        }

        // A published one with an edit waiting, for a moderator's own changes beside it (F-0211).
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-1)), "posts/lighthouses-and-long-exposures.md", "Edit Writer", "Published words.", "An edit for the admin.", CommentStatus.Approved, now.AddDays(-1), now.AddHours(-1), now.AddDays(-1), "sample"), CancellationToken.None);

        // Twenty-one comments, and a deleted one's marker before the last, for Show more (F-0212).
        for (var i = 1; i <= 22; i++)
        {
            var at = now.AddDays(-40).AddHours(i);
            var deleted = i == 21;
            await store.SaveAsync(new Comment(Comment.NewId(at), "posts/small-things-the-audio-plug.md", deleted ? "" : $"Plug {i}", deleted ? "" : $"Plug comment {i}.", null, deleted ? CommentStatus.Deleted : CommentStatus.Approved, at, null, now, deleted ? "" : "sample"), CancellationToken.None);
        }

        // Twelve on another post, for a comment published at once behind Show more (U-11), and one
        // dated tomorrow, so a new comment's place by ID isn't simply the end of the list.
        for (var i = 1; i <= 12; i++)
        {
            var at = now.AddDays(-10).AddHours(i);
            await store.SaveAsync(new Comment(Comment.NewId(at), "posts/theming-with-light-dark-and-cascade-layers.md", $"Themer {i}", $"Theming comment {i}.", null, CommentStatus.Approved, at, null, now, "sample"), CancellationToken.None);
        }

        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(1)), "posts/theming-with-light-dark-and-cascade-layers.md", "Later Themer", "Theming comment from tomorrow.", null, CommentStatus.Approved, now.AddDays(1), null, now, "sample"), CancellationToken.None);

        // One to remove before one already removed, and one after them (U-23).
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-3)), "posts/toml-yaml-and-the-configs-in-between.md", "First Removable", "Remove me too.", null, CommentStatus.Approved, now.AddDays(-3), null, now, "sample"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-2)), "posts/toml-yaml-and-the-configs-in-between.md", "", "", null, CommentStatus.Removed, now.AddDays(-2), null, now, ""), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-1)), "posts/toml-yaml-and-the-configs-in-between.md", "Last Reader", "Stays after them.", null, CommentStatus.Approved, now.AddDays(-1), null, now, "sample"), CancellationToken.None);

        // Two comments, two deleted ones in a row and another, for the screenshots.
        var shots = new[] { ("Plan Reader", "Plans in pull requests save a lot of guessing."), ("", ""), ("", ""), ("Second Reader", "> Plans in pull requests\nAgreed, and the summary helps.") };
        for (var i = 0; i < shots.Length; i++)
        {
            var at = now.AddDays(-5).AddHours(i);
            var (name, text) = shots[i];
            await store.SaveAsync(new Comment(Comment.NewId(at), "posts/reviewing-opentofu-plans-in-pull-requests.md", name, text, null, name.Length == 0 ? CommentStatus.Deleted : CommentStatus.Approved, at, null, now, name.Length == 0 ? "" : "sample"), CancellationToken.None);
        }

        // A long one with three links, for a reply quoting it (F-0250).
        await store.SaveAsync(new Comment(Comment.NewId(now.AddDays(-1)), "posts/chiseled-net-images-in-practice.md", "Long Writer", LongLinked, null, CommentStatus.Approved, now.AddDays(-1), null, now, "sample"), CancellationToken.None);

        await _factory.Services.GetRequiredService<CommentCatalog>().RefreshAsync(CancellationToken.None);
    }

    /// <summary>Gets a published comment of 900 characters or more, with three links in its first line.</summary>
    public static string LongLinked { get; } =
        "Three to read: https://example.com/one https://example.com/two https://example.com/three\n"
        + string.Join(' ', Enumerable.Repeat("Images without a shell are smaller and have less to patch.", 15));

    /// <summary>Gets the absolute address of a path on the site.</summary>
    /// <param name="path">A path such as <c>/blog/hello-world</c>.</param>
    /// <returns>The address.</returns>
    public string At(string path) => new Uri(BaseAddress, path).ToString();

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
