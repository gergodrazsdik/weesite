using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content;
using Weesite.Web.Admin;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>What visitors send: the form, its token and proof of work, the limits, and signed-in editors' comments.</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task The_comment_count_offers_to_write_one_only_where_the_form_can_show()
    {
        // F-0246: a closed post, or a page without JavaScript, has no form to write in.
        using var copy = new SiteCopy();
        Close(copy, "posts/notes-on-dialing-in-espresso.md");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        var now = DateTimeOffset.UtcNow;
        var store = site.Services.GetRequiredService<ICommentStore>();
        await store.SaveAsync(new Comment(Comment.NewId(now), "posts/notes-on-dialing-in-espresso.md", "Ada", "On a closed post.", null, CommentStatus.Approved, now, null, now, "x"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Bob", "On an open post.", null, CommentStatus.Approved, now, null, now, "y"), CancellationToken.None);
        await site.Services.GetRequiredService<CommentCatalog>().RefreshAsync(CancellationToken.None);
        using var client = site.CreateClient();

        var closed = await client.GetStringAsync(new Uri("/blog/notes-on-dialing-in-espresso", UriKind.Relative));
        var open = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(closed).Contains("aria-label=\"1 comment: read it\" data-read-none=");
        await Assert.That(closed).DoesNotContain("write one");
        await Assert.That(open).Contains("aria-label=\"1 comment: read it\" data-write-label=\"1 comment: read it or write one\"");
    }

    [Test]
    public async Task A_comments_time_is_taken_just_before_it_is_kept()
    {
        // F-0250: its time was taken before the limit's storage calls; a slow one put it in a range
        // a digest had already covered, and no moderator was mailed about it.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.ConfigureServices(s =>
            s.AddSingleton<IVisitorStore>(p => new SlowLimits(p.GetRequiredService<MemoryVisitorStore>(), clock))));
        using var client = site.CreateClient();
        var before = clock.GetUtcNow();

        await SendAsync(client, site, "Ada", "Slowly counted.");

        await Assert.That(Stored(site).Single().Created).IsGreaterThanOrEqualTo(before + SlowLimits.Delay);
    }

    [Test]
    public async Task A_comment_body_over_the_limit_is_refused_before_it_is_read()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        var text = new string('a', VisitorBody.MaxBytes);

        // The limit answers before the endpoint reads anything.
        using var post = new HttpRequestMessage(HttpMethod.Post, new Uri("/visitor/comments", UriKind.Relative))
        {
            Content = JsonContent.Create(new { post = Post, name = "Ada", text }),
        };
        await post.Content.LoadIntoBufferAsync();
        using var posted = await client.SendAsync(post);
        using var edit = new HttpRequestMessage(HttpMethod.Put, new Uri($"/visitor/comments/0000000000000000000deadbeef?post={Post}", UriKind.Relative))
        {
            Content = new StringContent($"{{\"text\":\"{text}\"}}", Encoding.UTF8, "application/json"),
        };
        using var edited = await client.SendAsync(edit);
        using var react = new HttpRequestMessage(HttpMethod.Post, new Uri("/visitor/reactions", UriKind.Relative))
        {
            Content = new StringContent($"{{\"post\":\"{Post}\",\"kind\":\"like\",\"proof\":\"{text}\"}}", Encoding.UTF8, "application/json"),
        };
        using var reacted = await client.SendAsync(react);

        await Assert.That(posted.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
        await Assert.That(reacted.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
        await Assert.That(edited.StatusCode).IsEqualTo(HttpStatusCode.RequestEntityTooLarge);
        await Assert.That(Stored(site)).IsEmpty();
    }

    [Test]
    public async Task A_body_without_a_length_is_read_no_further_than_the_limit()
    {
        // A chunked request has no Content-Length: the endpoints' reader stops at the limit itself.
        var large = new MemoryStream(Encoding.UTF8.GetBytes($"{{\"text\":\"{new string('a', VisitorBody.MaxBytes * 4)}\"}}"));
        var context = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        context.Request.Body = large;
        var small = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        small.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"text\":\"Fine.\",\"proof\":\"1:x\"}"));
        var broken = new Microsoft.AspNetCore.Http.DefaultHttpContext();
        broken.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{\"text\":"));
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);

        var refused = await VisitorBody.ReadJsonAsync<CommentEdit>(context, options);
        var read = await VisitorBody.ReadJsonAsync<CommentEdit>(small, options);
        var bad = await VisitorBody.ReadJsonAsync<CommentEdit>(broken, options);

        await Assert.That(refused.TooLarge).IsTrue();
        await Assert.That(refused.Value).IsNull();
        await Assert.That(large.Position).IsLessThanOrEqualTo(VisitorBody.MaxBytes + 1);
        await Assert.That(read.Value).IsEqualTo(new CommentEdit("Fine.", "1:x"));
        await Assert.That((bad.Value, bad.TooLarge)).IsEqualTo(((CommentEdit?)null, false));
    }

    [Test]
    public async Task Text_far_over_the_limit_is_refused_before_it_is_normalized()
    {
        await Assert.That(VisitorText.IsFarTooLong(new string('a', CommentDesk.TextMax * VisitorText.SlackFactor), CommentDesk.TextMax)).IsFalse();
        await Assert.That(VisitorText.IsFarTooLong(new string('a', (CommentDesk.TextMax * VisitorText.SlackFactor) + 1), CommentDesk.TextMax)).IsTrue();
        await Assert.That(VisitorText.IsFarTooLong(null, CommentDesk.TextMax)).IsFalse();

        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        using var name = await Submit(client, site, new string('n', 1000), "Fine.");
        using var text = await Submit(client, site, "Ada", new string('t', 5000));

        await Assert.That((await Json(name)).GetProperty("error").GetString()).IsEqualTo("bad-name");
        await Assert.That((await Json(text)).GetProperty("error").GetString()).IsEqualTo("bad-text");
    }

    [Test]
    public async Task A_form_token_takes_one_comment()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();
        var token = (await Json(await client.GetAsync(new Uri($"/visitor/comments/form?post={Post}", UriKind.Relative)))).GetProperty("token").GetString();

        using var first = await Submit(client, site, "Ada", "One", token: token);
        using var again = await Submit(client, site, "Ada", "Two", token: token);
        using var fresh = await Submit(client, site, "Ada", "Three");

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(again.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That((await Json(again)).GetProperty("error").GetString()).IsEqualTo("expired");
        await Assert.That(fresh.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(Stored(site).Select(c => c.Text)).IsEquivalentTo(["One", "Three"]);
    }

    [Test]
    public async Task A_signed_in_admin_comments_under_their_name_published_at_once()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var admin = AdminClient(site);

        using var sent = await admin.PostAsJsonAsync(new Uri("/visitor/comments", UriKind.Relative), new { post = Post, name = "Someone else", text = "From the editor." });
        var answer = await Json(sent);
        var page = await site.CreateClient().GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(sent.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(answer.GetProperty("name").GetString()).IsEqualTo("Test Editor");
        await Assert.That(answer.GetProperty("status").GetString()).IsEqualTo("approved");
        await Assert.That(answer.GetProperty("by").GetString()).IsEqualTo("editor");
        await Assert.That(page).Contains("class=\"comment by-editor\"");
        await Assert.That(page).Contains("<span class=\"comment-name\">Test Editor</span>");
        await Assert.That(page).Contains("<span class=\"comment-mark\">editor</span>");
        await Assert.That(page).Contains("From the editor.");
    }

    [Test]
    public async Task An_author_comments_at_once_on_their_post_and_waits_on_another()
    {
        using var copy = new SiteCopy();
        var author = EditorRights.AuthorId("editor@example.com");
        await File.WriteAllTextAsync(
            Path.Combine(copy.Root, "content", "posts", "mine.md"),
            $"---\ntitle: Mine\nslug: mine\ndate: 2026-11-01\nauthor: {author}\n---\n\nMy post.\n");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var writer = Client(site, EditorRole.Author);

        var own = await Json(await writer.PostAsJsonAsync(new Uri("/visitor/comments", UriKind.Relative), new { post = "mine", text = "On my post." }));
        var other = await Json(await writer.PostAsJsonAsync(new Uri("/visitor/comments", UriKind.Relative), new { post = Post, text = "On someone else's." }));
        var me = await writer.GetFromJsonAsync<CommentViewer>(new Uri("/visitor/comments/me?post=mine", UriKind.Relative));
        var notMine = await writer.GetFromJsonAsync<CommentViewer>(new Uri($"/visitor/comments/me?post={Post}", UriKind.Relative));
        var visitor = await site.CreateClient().GetFromJsonAsync<CommentViewer>(new Uri($"/visitor/comments/me?post={Post}", UriKind.Relative));

        await Assert.That(own.GetProperty("status").GetString()).IsEqualTo("approved");
        await Assert.That(own.GetProperty("by").GetString()).IsEqualTo("author");
        await Assert.That(other.GetProperty("status").GetString()).IsEqualTo("pending");
        await Assert.That(other.GetProperty("by").GetString()).IsEqualTo("editor");
        await Assert.That(me).IsEqualTo(new CommentViewer(true, "Test Editor", "author", true, false));
        await Assert.That(notMine).IsEqualTo(new CommentViewer(true, "Test Editor", "editor", false, false));
        await Assert.That(visitor).IsEqualTo(new CommentViewer(false, null, null, false, false));
    }

    [Test]
    public async Task The_form_says_less_and_takes_a_thousand_characters()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);

        var page = await site.CreateClient().GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(page).Contains("maxlength=\"1000\"");
        await Assert.That(page).DoesNotContain("Shown with your comment.");
        await Assert.That(page).DoesNotContain("Only this browser can edit or delete your comment");
    }

    [Test]
    public async Task The_form_endpoint_says_whether_a_post_takes_comments()
    {
        using var copy = new SiteCopy();
        Close(copy, "posts/notes-on-dialing-in-espresso.md");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();

        var open = await Json(await client.GetAsync(new Uri($"/visitor/comments/form?post={Post}", UriKind.Relative)));
        var closed = await Json(await client.GetAsync(new Uri("/visitor/comments/form?post=notes-on-dialing-in-espresso", UriKind.Relative)));
        var draft = await Json(await client.GetAsync(new Uri("/visitor/comments/form?post=a-long-draft-of-walks-and-scripts", UriKind.Relative)));
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        var closedPage = await client.GetStringAsync(new Uri("/blog/notes-on-dialing-in-espresso", UriKind.Relative));

        await Assert.That(open.GetProperty("open").GetBoolean()).IsTrue();
        await Assert.That(open.GetProperty("token").GetString()).IsNotNull().And.IsNotEmpty();
        await Assert.That(closed.GetProperty("open").GetBoolean()).IsFalse();
        await Assert.That(draft.GetProperty("open").GetBoolean()).IsFalse();
        await Assert.That(page).Contains("<ws-comments hidden data-post=\"hello-world\" data-key=\"posts/hello-world.md\"");
        await Assert.That(page).Contains("src=\"/comments.");
        await Assert.That(page).Contains("No comments yet.");
        await Assert.That(closedPage).DoesNotContain("<ws-comments");
        await Assert.That(closedPage).DoesNotContain("src=\"/comments.");
    }

    [Test]
    public async Task Without_javascript_an_open_post_says_commenting_needs_it()
    {
        // Where the form would be (U-65); a closed post has no form to miss.
        using var copy = new SiteCopy();
        Close(copy, "posts/notes-on-dialing-in-espresso.md");
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();

        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));
        var closedPage = await client.GetStringAsync(new Uri("/blog/notes-on-dialing-in-espresso", UriKind.Relative));

        await Assert.That(page).Contains("<noscript><p class=\"comments-no-script\">Writing a comment");
        await Assert.That(page).Contains("needs JavaScript, which is turned off in your browser.</p></noscript>");
        await Assert.That(page.IndexOf("comments-no-script", StringComparison.Ordinal)).IsLessThan(page.IndexOf("<ws-comments", StringComparison.Ordinal));
        await Assert.That(closedPage).DoesNotContain("comments-no-script");

        // A post closed to comments still has React: a line under the post's actions says it needs
        // JavaScript; an open post says it once, where the form would be.
        await Assert.That(closedPage).Contains("<noscript><p class=\"reactions-no-script\">Reacting needs JavaScript, which is turned off in your browser.</p></noscript>");
        await Assert.That(page).DoesNotContain("reactions-no-script");
    }

    [Test]
    public async Task A_comment_waits_for_moderation_and_only_its_token_reads_it()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var sent = await Submit(client, site, "Ada", "A fine post.");
        var mine = await Json(sent);
        var id = mine.GetProperty("id").GetString()!;
        var token = mine.GetProperty("token").GetString()!;
        var own = await Json(await Own(client, HttpMethod.Get, id, token));
        using var wrong = await Own(client, HttpMethod.Get, id, Comment.NewToken());
        using var none = await Own(client, HttpMethod.Get, id, null);
        var page = await client.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(sent.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(mine.GetProperty("status").GetString()).IsEqualTo("pending");
        await Assert.That(token.Length).IsGreaterThanOrEqualTo(43);
        await Assert.That(own.GetProperty("text").GetString()).IsEqualTo("A fine post.");
        await Assert.That(own.TryGetProperty("token", out var again) && again.ValueKind == JsonValueKind.String).IsFalse();
        await Assert.That(wrong.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(none.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(page).DoesNotContain("A fine post.");

        // Only the token's hash is kept.
        var stored = Stored(site).Single();
        await Assert.That(stored.TokenHash).IsEqualTo(Comment.HashOf(token));
        await Assert.That(stored.TokenHash).DoesNotContain(token);
    }

    [Test]
    public async Task The_answers_give_a_comments_time_as_the_site_shows_it()
    {
        // F-0336: a comment the script adds shows its time as the server renders one, in the site's
        // zone and clock, not the browser's locale; the server formats it.
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        var mine = await Json(await Submit(client, site, "Ada", "What time is it?"));
        var id = mine.GetProperty("id").GetString()!;
        var own = await Json(await Own(client, HttpMethod.Get, id, mine.GetProperty("token").GetString()));
        var shown = site.Services.GetRequiredService<ContentCatalogProvider>().Current.Site.FormatTime(Stored(site).Single().Created);

        await Assert.That(mine.GetProperty("createdText").GetString()).IsEqualTo(shown);
        await Assert.That(own.GetProperty("createdText").GetString()).IsEqualTo(shown);
    }

    [Test]
    public async Task Without_a_proof_of_work_nothing_is_kept()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var none = await Submit(client, site, "Ada", "Hello", proof: "");
        using var forged = await Submit(client, site, "Ada", "Hello", proof: "12:forged");
        var error = await Json(none);

        await Assert.That(none.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(error.GetProperty("error").GetString()).IsEqualTo("no-proof");
        await Assert.That(error.GetProperty("message").GetString()).Contains("check didn't finish");
        await Assert.That(forged.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(Stored(site)).IsEmpty();
    }

    [Test]
    public async Task A_filled_honeypot_looks_like_success_and_keeps_nothing()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var sent = await Submit(client, site, "Bot", "Buy now", website: "https://spam.example");
        var answer = await Json(sent);

        await Assert.That(sent.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(answer.GetProperty("token").GetString()).IsNotNull();
        await Assert.That(Stored(site)).IsEmpty();
    }

    [Test]
    public async Task A_comment_sent_too_soon_is_refused_with_the_text_left_to_send_again()
    {
        // The clock stands still: on a busy CI runner, fetching the form and solving its proof
        // took more than the 3 seconds, and the comment went through (F-0266).
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: new TestClock(), minimumSeconds: 3);
        using var client = site.CreateClient();

        using var sent = await Submit(client, site, "Ada", "Quick");
        var error = await Json(sent);

        await Assert.That(sent.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(error.GetProperty("error").GetString()).IsEqualTo("too-fast");
        await Assert.That(Stored(site)).IsEmpty();
    }

    [Test]
    [Arguments("Ada", "<a href=\"https://spam.example\">x</a>", "bad-text", "HTML links")]
    [Arguments("Ada", "[url=https://spam.example]x[/url]", "bad-text", "HTML links")]
    [Arguments("Ada", "https://a.example https://b.example https://c.example https://d.example", "bad-text", "at most 3 links")]
    [Arguments("Ada", "", "bad-text", "Write a comment")]
    [Arguments("https://spam.example", "Hi", "bad-name", "without links")]
    [Arguments("", "Hi", "bad-name", "Enter your name")]
    public async Task Names_and_text_follow_the_plain_text_rules(string name, string text, string code, string message)
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var sent = await Submit(client, site, name, text);
        var error = await Json(sent);

        await Assert.That(sent.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(error.GetProperty("error").GetString()).IsEqualTo(code);
        await Assert.That(error.GetProperty("message").GetString()).Contains(message);
    }

    [Test]
    public async Task Long_text_is_refused_with_the_limit()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var tooLong = await Submit(client, site, "Ada", new string('a', CommentDesk.TextMax + 1));
        using var longest = await Submit(client, site, "Ada", new string('a', CommentDesk.TextMax));

        await Assert.That((await Json(tooLong)).GetProperty("message").GetString()).Contains("1000");
        await Assert.That(longest.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task An_address_has_an_hourly_limit()
    {
        await using var root = new SiteFactory();
        await using var site = Site(root, perHour: 1);
        using var client = site.CreateClient();

        using var first = await Submit(client, site, "Ada", "One");
        using var second = await Submit(client, site, "Ada", "Two");
        using var otherAddress = await Submit(client, site, "Bob", "Three", address: "203.0.113.42");

        await Assert.That(first.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That((await Json(second)).GetProperty("error").GetString()).IsEqualTo("too-many");
        await Assert.That(otherAddress.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    public async Task What_every_post_page_reads_is_left_out_of_the_per_minute_limit()
    {
        // Each post page asks for a form token and the reader's own comments; sending stays limited.
        await using var root = new SiteFactory();
        await using var site = Site(root, more: b => b.UseSetting("RateLimits:VisitorPerMinute", "1"));
        using var client = site.CreateClient();
        client.DefaultRequestHeaders.Add("X-Forwarded-For", Address);

        var reads = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            using var form = await client.GetAsync(new Uri($"/visitor/comments/form?post={Post}", UriKind.Relative));
            using var own = await Own(client, HttpMethod.Get, "0000000000000000000deadbeef", Comment.NewToken());
            reads.Add(form.StatusCode);
            reads.Add(own.StatusCode);
        }

        using var first = await Submit(client, site, "Ada", "One", token: "x", proof: "1:x");
        using var second = await Submit(client, site, "Ada", "Two", token: "x", proof: "1:x");

        await Assert.That(reads).DoesNotContain(HttpStatusCode.TooManyRequests);
        await Assert.That(first.StatusCode).IsNotEqualTo(HttpStatusCode.TooManyRequests);
        await Assert.That(second.StatusCode).IsEqualTo(HttpStatusCode.TooManyRequests);
    }

    [Test]
    public async Task Closed_posts_and_a_site_without_comments_take_none()
    {
        using var copy = new SiteCopy();
        Close(copy, PostPath);
        await using var root = new SiteFactory(copy.Root);
        await using var site = Site(root);
        using var client = site.CreateClient();

        using var closed = await Submit(client, site, "Ada", "Hello", token: "x");

        using var off = new SiteCopy();
        Rewrite(off, json => json["comments"] = false);
        await using var offRoot = new SiteFactory(off.Root);
        await using var offSite = Site(offRoot);
        using var offClient = offSite.CreateClient();
        using var siteOff = await Submit(offClient, offSite, "Ada", "Hello", token: "x");
        var offPage = await offClient.GetStringAsync(new Uri($"/blog/{Post}", UriKind.Relative));

        await Assert.That(closed.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That((await Json(closed)).GetProperty("error").GetString()).IsEqualTo("closed");
        await Assert.That(siteOff.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(offPage).DoesNotContain("id=\"comments\"");
    }

    [Test]
    public async Task The_editor_form_closes_a_posts_comments_in_its_front_matter()
    {
        var form = EditorForm.New(ContentKind.Post, new DateOnly(2026, 11, 19));
        form.Title = "Quiet";
        form.Slug = "quiet";
        form.Body = "Text.";
        form.CloseComments = true;

        var draft = form.ToDraft(out var error);
        var markdown = draft!.ToMarkdown();
        var parsed = ContentParser.Parse("posts/quiet.md", markdown, "en").Item!;
        var reopened = parsed with { CommentsClosed = false };

        await Assert.That(error).IsNull();
        await Assert.That(markdown).Contains("comments: false");
        await Assert.That(parsed.CommentsClosed).IsTrue();
        await Assert.That(ContentDraft.From(reopened).ToMarkdown()).DoesNotContain("comments:");
        await Assert.That(EditorForm.From(ContentDraft.From(parsed), "posts/quiet.md", "v1").CloseComments).IsTrue();
    }
}
