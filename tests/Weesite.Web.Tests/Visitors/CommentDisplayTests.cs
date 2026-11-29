using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>How a post shows its comments: escaped text and links, marks, quotes, ten at a time, and the cached pages.</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task A_page_rendered_while_the_comments_reload_isnt_kept_in_the_cache()
    {
        // F-0245: a page that read the comments before a reload and was stored after its eviction
        // stayed in the output cache for its ten minutes, with the old comments.
        var store = new MemoryCommentStore();
        var cache = new CountingOutputCache();
        using var catalog = new CommentCatalog(store, cache, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<CommentCatalog>.Instance);
        await catalog.RefreshAsync(CancellationToken.None);
        var now = DateTimeOffset.UtcNow;

        // A render reads the comments; a published comment reloads them before the response is done.
        var during = Request();
        catalog.Guard(during.Context);
        catalog.Guard(during.Context);
        var shown = catalog.For(PostPath);
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", "Shown", null, CommentStatus.Approved, now, null, now, "x"), CancellationToken.None);
        await catalog.RefreshAsync(CancellationToken.None);
        var afterReload = cache.Evicted;
        await during.CompleteAsync();

        // A render with nothing reloaded meanwhile leaves the cache alone.
        var quiet = Request();
        catalog.Guard(quiet.Context);
        await quiet.CompleteAsync();

        await Assert.That(shown).IsEmpty();
        await Assert.That(afterReload).IsEqualTo(1);
        await Assert.That(during.Callbacks).IsEqualTo(1);
        await Assert.That(cache.Evicted).IsEqualTo(2);
    }

    [Test]
    public async Task A_reply_may_quote_the_links_of_the_posts_comments()
    {
        // F-0250: Reply quotes a comment; its links counted against the reply's own three.
        await using var root = new SiteFactory();
        await using var site = Site(root);
        var now = DateTimeOffset.UtcNow;
        const string Linked = "See https://a.example/1, https://b.example/2 and www.c.example/3.";
        await site.Services.GetRequiredService<ICommentStore>().SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", Linked, null, CommentStatus.Approved, now, null, now, "x"), CancellationToken.None);
        await site.Services.GetRequiredService<CommentCatalog>().RefreshAsync(CancellationToken.None);
        using var client = site.CreateClient();

        using var reply = await Submit(client, site, "Bob", $"Ada wrote:\n> {Linked}\n\nAnd https://d.example/4 too.");
        using var invented = await Submit(client, site, "Cy", "> https://x.example/1 https://x.example/2\n> https://x.example/3\n\nAnd https://d.example/4 too.");
        using var unquoted = await Submit(client, site, "Di", $"{Linked}\n\nAnd https://d.example/4 too.");

        await Assert.That(reply.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(invented.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(unquoted.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(VisitorText.Check($"> {Linked}\nhttps://d.example/4", 1000, quotable: new HashSet<string>(["https://a.example/1", "https://b.example/2", "https://www.c.example/3"]))).IsEqualTo(TextProblem.None);
    }

    [Test]
    public async Task The_first_load_clears_the_cached_pages_and_a_waiting_comment_doesnt()
    {
        // F-0213: a post cached before the first load would show no comments for minutes.
        var store = new MemoryCommentStore();
        var now = DateTimeOffset.UtcNow;
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", "Shown", null, CommentStatus.Approved, now, null, now, "x"), CancellationToken.None);
        var cache = new CountingOutputCache();
        using var catalog = new CommentCatalog(store, cache, new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(), TimeProvider.System, NullLogger<CommentCatalog>.Instance);

        await catalog.RefreshAsync(CancellationToken.None);
        var afterFirst = cache.Evicted;
        await store.SaveAsync(new Comment(Comment.NewId(now.AddSeconds(1)), PostPath, "Bob", "Waiting", null, CommentStatus.Pending, now, null, null, "y"), CancellationToken.None);
        var reloaded = await catalog.RefreshAsync(CancellationToken.None);

        await Assert.That(afterFirst).IsEqualTo(1);
        await Assert.That(reloaded).IsTrue();
        await Assert.That(cache.Evicted).IsEqualTo(1);
        await Assert.That(catalog.Waiting[PostPath]).IsEqualTo(1);
    }

    [Test]
    public async Task A_quote_of_a_quote_nests_four_deep_at_most()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var visitor = site.CreateClient();
        using var admin = AdminClient(site);

        // A reply to a reply, as Reply quotes it (the maintainer's UAT, 2026-11-20), and a thread five deep.
        var (reply, _) = await SendAsync(visitor, site, "Ada", "Bob wrote on 20 November 2026:\n> Ada wrote on 20 November 2026:\n> > hi there!!\n> \n> Hi\n\nwhatsup");
        var (deep, _) = await SendAsync(visitor, site, "Cy", "> > > > > five\nmine");
        await Moderate(admin, "approve", reply);
        await Moderate(admin, "approve", deep);
        var page = await visitor.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(page).Contains("<p>Bob wrote on 20 November 2026:</p><blockquote><p>Ada wrote on 20 November 2026:</p><blockquote><p>hi there!!</p></blockquote><p>Hi</p></blockquote><p>whatsup</p>");
        await Assert.That(page).Contains("<blockquote><blockquote><blockquote><blockquote><p>&gt; five</p></blockquote></blockquote></blockquote></blockquote><p>mine</p>");
    }

    [Test]
    public async Task Quotes_show_as_quotes_and_ten_comments_show_before_show_more()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root, perHour: 50);
        using var visitor = site.CreateClient();
        using var admin = AdminClient(site);

        var (quoted, _) = await SendAsync(visitor, site, "Ada", "> You wrote this\n| and this\nI agree.\n\nAlso, this.");
        await Moderate(admin, "approve", quoted);
        for (var i = 1; i <= 11; i++)
        {
            var (id, _) = await SendAsync(visitor, site, $"Visitor {i}", $"Comment number {i}.");
            await Moderate(admin, "approve", id);
        }

        var page = await visitor.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        var all = await visitor.GetStringAsync(new Uri($"/blog/{Post}?comments=all", UriKind.Relative));

        await Assert.That(page).Contains("<blockquote><p>You wrote this&#xA;and this</p></blockquote><p>I agree.</p><p>Also, this.</p>");
        await Assert.That(page).Contains("data-text=\"&gt; You wrote this");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<li hidden><article")).IsEqualTo(2);
        await Assert.That(page).Contains("<a href=\"?comments=all#comments\" data-show-more data-step=\"10\"");
        await Assert.That(page).Contains("Show more comments (2 more)");
        await Assert.That(all).DoesNotContain("<li hidden><article");
        await Assert.That(all).DoesNotContain("data-show-more");
    }

    [Test]
    public async Task The_markers_of_deleted_comments_dont_count_in_the_ten()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root, perHour: 50);
        using var visitor = site.CreateClient();
        using var admin = AdminClient(site);

        // Thirteen comments; their writers delete the first two, which leave markers (F-0206).
        var sent = new List<(string Id, string Token)>();
        for (var i = 1; i <= 13; i++)
        {
            var comment = await SendAsync(visitor, site, $"Visitor {i}", $"Comment number {i}.");
            await Moderate(admin, "approve", comment.Id);
            sent.Add(comment);
        }

        foreach (var (id, token) in sent.Take(2))
        {
            using var deleted = await Own(visitor, HttpMethod.Delete, id, token);
            await Assert.That(deleted.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        }

        var page = await visitor.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        // Ten comments and the markers before them show, the two in a row as one line (U-23); the eleventh waits.
        await Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<article class=\"comment deleted\"")).IsEqualTo(1);
        await Assert.That(page).Contains("<span class=\"comment-deleted\">2 comments in a row were deleted by their writers.</span>");
        await Assert.That(System.Text.RegularExpressions.Regex.Count(page, "<li hidden><article")).IsEqualTo(1);
        await Assert.That(page).Contains("Show more comments (1 more)");
        await Assert.That(page[page.IndexOf("<li hidden><article", StringComparison.Ordinal)..]).Contains("Comment number 13.");
    }

    [Test]
    public async Task The_post_shows_approved_comments_as_escaped_text_with_ugc_links()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var admin = AdminClient(site);

        var (id, _) = await SendAsync(client, site, "Ada & Co", "If x < y & z, see https://example.com/a_(b).\nSecond line.");
        await Moderate(admin, "approve", id);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(page).Contains("<h2 id=\"comments-heading\">Comments</h2>");
        await Assert.That(page).Contains($"<article class=\"comment\" id=\"comment-{id}\"");
        await Assert.That(page).Contains("Ada &amp; Co");
        await Assert.That(page).Contains("If x &lt; y &amp; z, see <a href=\"https://example.com/a_(b)\" rel=\"ugc nofollow noopener\">https://example.com/a_(b)</a>.&#xA;Second line.");
    }

    [Test]
    [Arguments("example-author", "example-author", "author")]
    [Arguments("example-author", "someone-else", "editor")]
    [Arguments("example-author", null, "editor")]
    [Arguments(null, null, "editor")]
    [Arguments("", "", "editor")]
    [Arguments(null, "example-author", "editor")]
    public async Task Only_the_posts_own_author_gets_the_author_mark(string? postAuthor, string? writerAuthor, string mark) =>
        // F-0205: a post without an author and an editor without a profile don't make an author.
        await Assert.That(CommentDesk.MarkOf(postAuthor, writerAuthor)).IsEqualTo(mark);
}
