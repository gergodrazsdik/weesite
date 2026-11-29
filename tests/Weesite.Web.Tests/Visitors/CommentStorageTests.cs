using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>How long comments are kept and how replicas see changes: the clean-ups, the catalog's reloads, and no addresses. The stores have contract tests of their own (CommentStoreTests).</summary>
internal sealed partial class CommentTests
{
    [Test]
    public async Task Comments_and_edits_that_wait_thirty_days_go()
    {
        var store = new MemoryCommentStore();
        var clock = new TestClock();
        var now = clock.GetUtcNow();
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", "Never moderated", null, CommentStatus.Pending, now, null, null, "x"), CancellationToken.None);
        var edited = Comment.NewId(now.AddSeconds(1));
        await store.SaveAsync(new Comment(edited, PostPath, "Bob", "Published", "Edit never moderated", CommentStatus.Approved, now, now, now, "y"), CancellationToken.None);
        using var cleanUp = new CommentCleanUp(store, clock, NullLogger<CommentCleanUp>.Instance);

        clock.Advance(TimeSpan.FromDays(CommentCleanUp.PendingDays - 1));
        await store.SaveAsync(new Comment(Comment.NewId(clock.GetUtcNow()), PostPath, "Cy", "Recent", null, CommentStatus.Pending, clock.GetUtcNow(), null, null, "z"), CancellationToken.None);
        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(0);
        clock.Advance(TimeSpan.FromDays(2));
        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(2);

        var left = await store.ListAsync(CancellationToken.None);
        await Assert.That(left.Select(c => c.Text)).IsEquivalentTo(["Published", "Recent"]);
        await Assert.That(left.Single(c => c.Id == edited).PendingText).IsNull();
        await Assert.That(left.Single(c => c.Id == edited).Status).IsEqualTo(CommentStatus.Approved);
    }

    [Test]
    public async Task The_clean_up_leaves_a_comment_that_changed_since_it_listed_it()
    {
        var inner = new MemoryCommentStore();
        var racing = new RacingStore(inner);
        var clock = new TestClock();
        var now = clock.GetUtcNow();
        var id = Comment.NewId(now);
        await inner.SaveAsync(new Comment(id, PostPath, "Ada", "Removed words", null, CommentStatus.Removed, now, null, now, "x"), CancellationToken.None);
        using var cleanUp = new CommentCleanUp(racing, clock, NullLogger<CommentCleanUp>.Instance);
        clock.Advance(TimeSpan.FromDays(CommentCleanUp.RejectedDays + 1));

        racing.Meanwhile = c => c with { Name = "Changed meanwhile" };
        var first = await cleanUp.CleanUpAsync(CancellationToken.None);
        var second = await cleanUp.CleanUpAsync(CancellationToken.None);

        await Assert.That(first).IsEqualTo(0);
        await Assert.That(second).IsEqualTo(1);
        await Assert.That((await inner.GetAsync(PostPath, id, CancellationToken.None))!.Name).IsEmpty();
    }

    [Test]
    public async Task Another_replica_sees_a_change_when_the_version_moves()
    {
        var store = new MemoryCommentStore();
        using var one = Catalog(store);
        using var two = Catalog(store);
        await one.RefreshAsync(CancellationToken.None);
        await two.RefreshAsync(CancellationToken.None);
        var now = DateTimeOffset.UtcNow;

        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", "Shown", null, CommentStatus.Approved, now, null, now, "x"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Bob", "Waiting", null, CommentStatus.Pending, now, null, null, "y"), CancellationToken.None);

        await Assert.That(two.For(PostPath)).IsEmpty();
        await Assert.That(await two.RefreshAsync(CancellationToken.None)).IsTrue();
        await Assert.That(two.For(PostPath).Select(c => c.Text)).IsEquivalentTo(["Shown"]);
        await Assert.That(await two.RefreshAsync(CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task Rejected_comments_go_after_thirty_days()
    {
        var store = new MemoryCommentStore();
        var clock = new TestClock();
        var now = clock.GetUtcNow();
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Ada", "Old reject", null, CommentStatus.Rejected, now, null, now, "x"), CancellationToken.None);
        await store.SaveAsync(new Comment(Comment.NewId(now), PostPath, "Bob", "Approved", null, CommentStatus.Approved, now, null, now, "y"), CancellationToken.None);
        using var cleanUp = new CommentCleanUp(store, clock, NullLogger<CommentCleanUp>.Instance);

        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(0);
        clock.Advance(TimeSpan.FromDays(CommentCleanUp.RejectedDays + 1));
        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(1);
        await Assert.That((await store.ListAsync(CancellationToken.None)).Select(c => c.Text)).IsEquivalentTo(["Approved"]);
    }

    [Test]
    public async Task A_removed_comment_loses_its_text_after_thirty_days_and_keeps_its_marker()
    {
        // T-0180: a moderator removed it once published; its place stays.
        var store = new MemoryCommentStore();
        var clock = new TestClock();
        var now = clock.GetUtcNow();
        var id = Comment.NewId(now);
        await store.SaveAsync(new Comment(id, PostPath, "Ada", "Removed words", null, CommentStatus.Removed, now, null, now, "x"), CancellationToken.None);
        using var cleanUp = new CommentCleanUp(store, clock, NullLogger<CommentCleanUp>.Instance);

        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(0);
        clock.Advance(TimeSpan.FromDays(CommentCleanUp.RejectedDays + 1));
        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(1);
        await Assert.That(await cleanUp.CleanUpAsync(CancellationToken.None)).IsEqualTo(0);

        var kept = await store.GetAsync(PostPath, id, CancellationToken.None);
        await Assert.That(kept!.Status).IsEqualTo(CommentStatus.Removed);
        await Assert.That(kept.Name).IsEmpty();
        await Assert.That(kept.Text).IsEmpty();
        await Assert.That(kept.TokenHash).IsEmpty();
    }

    [Test]
    public async Task No_address_reaches_the_logs_or_the_stored_comments()
    {
        using var log = new LogLines();
        await using var root = new SiteFactory();
        await using var site = Site(root, log: log);
        using var client = site.CreateClient();

        await SendAsync(client, site, "Ada", "Hello there");
        using var refused = await Submit(client, site, "Ada", "<a href=\"https://spam.example\">x</a>");

        await Assert.That(log.Lines.Where(l => l.Contains(Address, StringComparison.Ordinal))).IsEmpty();
        await Assert.That(log.Lines.Any(l => l.Contains("a comment arrived", StringComparison.Ordinal))).IsTrue();
        var stored = Stored(site).Single();
        await Assert.That($"{stored.Name}|{stored.Text}|{stored.Post}|{stored.TokenHash}").DoesNotContain(Address);
        await Assert.That(site.Services.GetRequiredService<MemoryVisitorStore>().Keys.Any(k => k.Contains(Address, StringComparison.Ordinal))).IsFalse();
    }
}
