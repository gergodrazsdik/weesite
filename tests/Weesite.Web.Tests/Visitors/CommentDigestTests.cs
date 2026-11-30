using MailKit.Net.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Weesite.Content;
using Weesite.Web.Admin;
using Weesite.Web.Email;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>The moderators' digest (F-0231, VIS-02, AGT-03): who gets what, one recipient at a time, and failures.</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task A_recipient_the_server_refuses_for_good_doesnt_make_the_others_get_it_again()
    {
        // F-0231: a recipient refused at RCPT made the digest go back, and the next minute sent the
        // first moderator the same mail again, every minute; the third never got theirs.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var mail = new ScriptedSender { ["refused@example.com"] = () => new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, MailboxAddress.Parse("refused@example.com"), "No such mailbox") };
        using var sender = Digests(site, mail, clock);
        var sent = new List<int>();
        for (var minute = 0; minute < 5; minute++)
        {
            sent.Add(await sender.RunOnceAsync(CancellationToken.None));
            clock.Advance(DigestSender.Tick);
        }

        await Assert.That(sent).IsEquivalentTo([2, 0, 0, 0, 0], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(mail.Sent.Select(m => m.To)).IsEquivalentTo(["first@example.com", "third@example.com"]);
        await Assert.That(mail.Tried.Count(to => to == "refused@example.com")).IsEqualTo(1);
    }

    [Test]
    public async Task A_recipient_whose_send_failed_gets_it_a_minute_later_and_the_others_only_once()
    {
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        // The second recipient's send fails once, as a server that's busy for a moment does.
        var failures = 1;
        var mail = new ScriptedSender { ["refused@example.com"] = () => failures-- > 0 ? new IOException("The server didn't answer.") : null };
        using var one = Digests(site, mail, clock);
        using var two = Digests(site, mail, clock, one.States);
        var first = await one.RunOnceAsync(CancellationToken.None);

        // A comment that arrives meanwhile waits for the next digest; it isn't in the owed mail.
        await SendAsync(client, site, "Bob", "A later comment.");
        clock.Advance(DigestSender.Tick);
        var retried = await Task.WhenAll(one.RunOnceAsync(CancellationToken.None), two.RunOnceAsync(CancellationToken.None));
        clock.Advance(DigestSender.Tick);
        var quiet = await one.RunOnceAsync(CancellationToken.None);

        await Assert.That(first).IsEqualTo(2);
        await Assert.That(retried.Sum()).IsEqualTo(1);
        await Assert.That(quiet).IsEqualTo(0);
        await Assert.That(mail.Sent.Select(m => m.To)).IsEquivalentTo(["first@example.com", "third@example.com", "refused@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(mail.Sent[^1].Text).Contains("A comment to moderate.").And.DoesNotContain("A later comment.");

        // The next digest, an hour after the first, has the later one for everyone.
        clock.Advance(DigestSender.Interval);
        await Assert.That(await one.RunOnceAsync(CancellationToken.None)).IsEqualTo(3);
        await Assert.That(mail.Sent.Skip(3).All(m => m.Text.Contains("A later comment.", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task A_mail_still_failing_when_the_next_digest_is_due_is_given_up()
    {
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var mail = new ScriptedSender { ["refused@example.com"] = () => new IOException("The server didn't answer.") };
        using var sender = Digests(site, mail, clock);
        await sender.RunOnceAsync(CancellationToken.None);
        for (var minute = 0; minute < 3; minute++)
        {
            clock.Advance(DigestSender.Tick);
            await sender.RunOnceAsync(CancellationToken.None);
        }

        var triesWithinTheHour = mail.Tried.Count(to => to == "refused@example.com");
        clock.Advance(DigestSender.Interval);
        await sender.RunOnceAsync(CancellationToken.None);
        clock.Advance(DigestSender.Tick);
        await sender.RunOnceAsync(CancellationToken.None);

        await Assert.That(triesWithinTheHour).IsEqualTo(4);
        await Assert.That(mail.Tried.Count(to => to == "refused@example.com")).IsEqualTo(4);
        await Assert.That(mail.Sent.Count(m => m.To == "first@example.com")).IsEqualTo(1);
        await Assert.That((await sender.States.GetAsync("comments", CancellationToken.None))!.Owed).IsEmpty();
    }

    [Test]
    public async Task A_digest_stopped_halfway_sends_the_rest_the_next_minute_and_nobody_twice()
    {
        // F-0269: a shutdown during the sends (a deploy's revision swap) left the hour claimed and
        // nobody owed, so the recipients after the first never got theirs.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        using var stopping = new CancellationTokenSource();
        var mail = new ScriptedSender();
        mail.AfterSent = stopping.Cancel;
        using var stopped = Digests(site, mail, clock);
        using var next = Digests(site, mail, clock, stopped.States);
        try
        {
            await stopped.RunOnceAsync(stopping.Token);
        }
        catch (OperationCanceledException)
        {
            // Shutting down stops the other digests' turn too.
        }

        mail.AfterSent = null;
        clock.Advance(DigestSender.Tick);
        var rest = await next.RunOnceAsync(CancellationToken.None);

        await Assert.That(rest).IsEqualTo(2);
        await Assert.That(mail.Sent.Select(m => m.To)).IsEquivalentTo(["first@example.com", "refused@example.com", "third@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await next.States.GetAsync("comments", CancellationToken.None))!.Owed).IsEmpty();
    }

    [Test]
    public async Task A_digest_lost_halfway_is_finished_by_another_replica_and_the_lost_one_stops()
    {
        // F-0269: a replica that stalls mid-send (or is lost: the memory limit, F-0268) leaves the
        // rest owed; once it hasn't written the state for longer than a send may take (F-0316),
        // another replica sends them, and if the first comes back it finds the state moved on and
        // sends nothing more.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var stall = new TaskCompletionSource();
        var lostMail = new ScriptedSender();
        lostMail.Holds["refused@example.com"] = stall.Task;
        var otherMail = new ScriptedSender();
        using var lost = Digests(site, lostMail, clock);
        using var other = Digests(site, otherMail, clock, lost.States);
        var stalled = lost.RunOnceAsync(CancellationToken.None);
        await lostMail.Holding.Task;

        clock.Advance(DigestSender.TakeOver);
        var rest = await other.RunOnceAsync(CancellationToken.None);
        stall.SetException(new IOException("The connection was lost."));
        var lostSent = await stalled;

        await Assert.That(lostSent).IsEqualTo(1);
        await Assert.That(lostMail.Sent.Select(m => m.To)).IsEquivalentTo(["first@example.com"]);
        await Assert.That(rest).IsEqualTo(2);
        await Assert.That(otherMail.Sent.Select(m => m.To)).IsEquivalentTo(["refused@example.com", "third@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(lostMail.Tried).DoesNotContain("third@example.com");
        await Assert.That((await other.States.GetAsync("comments", CancellationToken.None))!.Owed).IsEmpty();
    }

    [Test]
    public async Task A_replica_slow_in_the_middle_of_a_send_isnt_taken_over_and_nobody_gets_it_twice()
    {
        // F-0316: the next minute, another replica took over any state that still owed mails, also
        // one whose replica was in the middle of a send that then succeeded: that recipient got
        // the digest twice.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", Moderators));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var slow = new TaskCompletionSource();
        var slowMail = new ScriptedSender();
        slowMail.Holds["refused@example.com"] = slow.Task;
        var otherMail = new ScriptedSender();
        using var busy = Digests(site, slowMail, clock);
        using var other = Digests(site, otherMail, clock, busy.States);
        var sending = busy.RunOnceAsync(CancellationToken.None);
        await slowMail.Holding.Task;

        clock.Advance(DigestSender.Tick);
        var meanwhile = await other.RunOnceAsync(CancellationToken.None);
        slow.SetResult();
        var sent = await sending;
        clock.Advance(DigestSender.Tick);
        var after = await other.RunOnceAsync(CancellationToken.None);

        await Assert.That(meanwhile).IsEqualTo(0);
        await Assert.That(after).IsEqualTo(0);
        await Assert.That(otherMail.Tried).IsEmpty();
        await Assert.That(sent).IsEqualTo(3);
        await Assert.That(slowMail.Sent.Select(m => m.To)).IsEquivalentTo(["first@example.com", "refused@example.com", "third@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        var state = (await busy.States.GetAsync("comments", CancellationToken.None))!;
        await Assert.That(state.Owed).IsEmpty();
        await Assert.That(state.SendingAt).IsNull();
    }

    [Test]
    public async Task An_owed_recipient_the_rebuilt_digest_has_no_mail_for_is_dropped_not_given_up()
    {
        // F-0327: a recipient still owed whose mail was gone when the digest was built again (their
        // comments moderated meanwhile) stayed owed, and was logged as a failure after the hour.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        using var log = new LogLines();
        using var loggers = LoggerFactory.Create(b => b.AddProvider(log));
        var digest = new FixedDigest { Mails = [Mail("first@example.com"), Mail("second@example.com")] };
        var mail = new ScriptedSender { ["second@example.com"] = () => new IOException("The server didn't answer.") };
        var states = new MemoryDigestStateStore();
        using var sender = new DigestSender([digest], states, mail, root.Services.GetRequiredService<ContentCatalogProvider>(), clock, loggers.CreateLogger<DigestSender>());
        var first = await sender.RunOnceAsync(CancellationToken.None);

        digest.Mails = [Mail("first@example.com")];
        clock.Advance(DigestSender.Tick);
        var retried = await sender.RunOnceAsync(CancellationToken.None);
        var owed = (await states.GetAsync(digest.Name, CancellationToken.None))!.Owed;
        clock.Advance(DigestSender.Interval);
        await sender.RunOnceAsync(CancellationToken.None);

        await Assert.That(first).IsEqualTo(1);
        await Assert.That(retried).IsEqualTo(0);
        await Assert.That(owed).IsEmpty();
        await Assert.That(mail.Tried.Count(to => to == "second@example.com")).IsEqualTo(1);
        await Assert.That(log.Lines).DoesNotContain(l => l.Contains("still failed", StringComparison.Ordinal));
    }

    private static DigestMail Mail(string to) => new(to, "A digest", "Text", "<p>Text</p>");

    /// <summary>A digest with the mails a test gives it, whatever the range.</summary>
    private sealed class FixedDigest : IDigest
    {
        public string Name => "fixed";

        public IReadOnlyList<DigestMail> Mails { get; set; } = [];

        public Task<IReadOnlyList<DigestMail>> BuildAsync(DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken) =>
            Task.FromResult(Mails);
    }

    [Test]
    public async Task Only_a_refused_recipient_or_an_unreadable_address_is_a_failure_for_good()
    {
        var mailbox = MailboxAddress.Parse("someone@example.com");
        var unreadable = new ParseException("Invalid addr-spec token.", 0, 0);

        await Assert.That(EmailFailure.IsPermanent(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, mailbox, "No such mailbox"))).IsTrue();
        await Assert.That(EmailFailure.IsPermanent(unreadable)).IsTrue();

        // A full or busy mailbox (4xx), a refused sender, or no connection may pass.
        await Assert.That(EmailFailure.IsPermanent(new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxBusy, mailbox, "Try later"))).IsFalse();
        await Assert.That(EmailFailure.IsPermanent(new SmtpCommandException(SmtpErrorCode.SenderNotAccepted, SmtpStatusCode.MailboxUnavailable, mailbox, "Not you"))).IsFalse();
        await Assert.That(EmailFailure.IsPermanent(new IOException("No connection."))).IsFalse();
    }

    [Test]
    public async Task The_comments_digest_reads_the_catalog_not_the_whole_table()
    {
        // F-0250: the digest listed every comment ever kept, every minute on every replica.
        var clock = new TestClock();
        await using var root = new SiteFactory();
        var counting = new CountingCommentStore();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", "boss@example.com").ConfigureServices(s => s.AddSingleton<ICommentStore>(counting)));
        using var client = site.CreateClient();
        await SendAsync(client, site, "Ada", "A comment to moderate.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));
        var digest = site.Services.GetServices<IDigest>().OfType<CommentsDigest>().Single();
        await digest.BuildAsync(clock.GetUtcNow().AddDays(-1), clock.GetUtcNow(), CancellationToken.None);

        var listsBefore = counting.Lists;
        var mails = await digest.BuildAsync(clock.GetUtcNow().AddDays(-1), clock.GetUtcNow(), CancellationToken.None);
        var quiet = await digest.BuildAsync(clock.GetUtcNow(), clock.GetUtcNow().AddMinutes(1), CancellationToken.None);

        await Assert.That(mails.Count).IsEqualTo(1);
        await Assert.That(mails[0].Text).Contains("A comment to moderate.");
        await Assert.That(quiet).IsEmpty();
        await Assert.That(counting.Lists).IsEqualTo(listsBefore);
    }

    [Test]
    public async Task A_digest_lists_at_most_fifty_comments_and_counts_the_rest()
    {
        var now = DateTimeOffset.UtcNow;
        var waiting = Enumerable.Range(0, CommentsDigest.MaxListed + 7)
            .Select(i => new Comment(Comment.NewId(now.AddSeconds(i)), PostPath, "Ada", $"Comment number {i}.", null, CommentStatus.Pending, now.AddSeconds(i), null, null, "x"))
            .ToList();
        await using var root = new SiteFactory();
        var site = root.Services.GetRequiredService<ContentCatalogProvider>().Current.Site;

        var mail = CommentsDigest.Build(site, "boss@example.com", waiting, new Dictionary<string, ContentItem>(), link: null);

        await Assert.That(mail.Subject).IsEqualTo($"{CommentsDigest.MaxListed + 7} comments wait for moderation on Example Site");
        await Assert.That(mail.Text).Contains($"Comment number {CommentsDigest.MaxListed - 1}.").And.DoesNotContain($"Comment number {CommentsDigest.MaxListed}.");
        await Assert.That(mail.Text).Contains("7 more aren't listed here.");
        await Assert.That(mail.Html).Contains("7 more aren&#39;t listed here.");
    }

    [Test]
    public async Task Without_a_base_url_the_digest_leaves_its_link_out_whatever_host_the_comment_came_to()
    {
        var clock = new TestClock();
        await using var root = new SiteFactory();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", "boss@example.com"));
        using var client = site.CreateClient();
        client.DefaultRequestHeaders.Host = "elsewhere.example";
        await Assert.That(await client.GetStringAsync(new Uri("/robots.txt", UriKind.Relative))).Contains("http://elsewhere.example/sitemap.xml");
        await SendAsync(client, site, "Ada", "Sent to another host name.");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var mail = new RecordingSender();
        using var sender = new DigestSender(site.Services.GetServices<IDigest>(), new MemoryDigestStateStore(), mail, site.Services.GetRequiredService<ContentCatalogProvider>(), clock, NullLogger<DigestSender>.Instance);
        await Assert.That(await sender.RunOnceAsync(CancellationToken.None)).IsEqualTo(1);

        var sent = mail.Sent.Single();
        await Assert.That(sent.Text).Contains("Sent to another host name.").And.DoesNotContain("elsewhere.example").And.DoesNotContain("/admin/comments");
        await Assert.That(sent.Html).DoesNotContain("elsewhere.example").And.DoesNotContain("<a href");
    }

    [Test]
    public async Task The_digest_goes_to_each_moderator_with_what_waits_for_them()
    {
        using var copy = new SiteCopy();
        var own = Path.Combine(copy.Root, "content", "posts", "notes-on-dialing-in-espresso.md");
        await File.WriteAllTextAsync(own, (await File.ReadAllTextAsync(own)).Replace("author: example-author", "author: " + EditorRights.AuthorId("writer@example.com"), StringComparison.Ordinal));
        await using var root = new SiteFactory(copy.Root);
        var clock = new TestClock();
        await using var site = Site(root, clock: clock, more: b => b.UseSetting("Site:Admins", "boss@example.com").UseSetting("Site:BaseUrl", "https://site.example"));
        using var client = site.CreateClient();
        await site.Services.GetRequiredService<IEditorStore>().SetAsync(new Editor("writer@example.com", EditorRole.Author, "boss@example.com", clock.GetUtcNow()), CancellationToken.None);

        await SendAsync(client, site, "Ada", "On the sample post, if x < y?");
        await SendAsync(client, site, "Bob", "On the writer's post", post: "notes-on-dialing-in-espresso");
        clock.Advance(DigestSender.Settle + TimeSpan.FromMinutes(1));

        var mail = new RecordingSender();
        using var sender = new DigestSender(site.Services.GetServices<IDigest>(), new MemoryDigestStateStore(), mail, site.Services.GetRequiredService<ContentCatalogProvider>(), clock, NullLogger<DigestSender>.Instance);
        var sent = await sender.RunOnceAsync(CancellationToken.None);

        await Assert.That(sent).IsEqualTo(2);
        var boss = mail.Sent.Single(m => m.To == "boss@example.com");
        var writer = mail.Sent.Single(m => m.To == "writer@example.com");
        await Assert.That(boss.Subject).IsEqualTo("2 comments wait for moderation on Example Site");
        await Assert.That(boss.Text).Contains("On the sample post").And.Contains("On the writer's post").And.Contains("https://site.example/admin/comments");
        await Assert.That(boss.Html).Contains("if x &lt; y?").And.DoesNotContain("x < y");
        await Assert.That(writer.Subject).IsEqualTo("1 comment waits for moderation on Example Site");
        await Assert.That(writer.Text).Contains("On the writer's post").And.DoesNotContain("On the sample post");

        // Within the hour, nothing more.
        await SendAsync(client, site, "Cy", "A later one");
        clock.Advance(TimeSpan.FromMinutes(5));
        await Assert.That(await sender.RunOnceAsync(CancellationToken.None)).IsEqualTo(0);
    }
}
