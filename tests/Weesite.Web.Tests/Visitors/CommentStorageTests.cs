using Azure.Data.Tables;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>Where comments are kept and for how long: the stores and their versions, the clean-ups, and no addresses.</summary>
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
    public async Task The_memory_store_saves_only_at_the_version_read()
    {
        var store = new MemoryCommentStore();
        var now = DateTimeOffset.UtcNow;
        var comment = new Comment(Comment.NewId(now), PostPath, "Ada", "One", null, CommentStatus.Pending, now, null, null, "x");

        var kept = await store.SaveAsync(comment, CancellationToken.None);
        var again = await store.SaveAsync(comment, CancellationToken.None);
        var changed = await store.SaveAsync(kept! with { Text = "Two" }, CancellationToken.None);
        var stale = await store.SaveAsync(kept with { Text = "Stale" }, CancellationToken.None);
        var staleDelete = await store.DeleteAsync(PostPath, comment.Id, CancellationToken.None, kept.Version);

        await Assert.That(kept.Version).IsNotNull();
        await Assert.That(kept.Stamp?.Length).IsEqualTo(16);
        await Assert.That(again).IsNull();
        await Assert.That(changed!.Version).IsNotEqualTo(kept.Version);
        await Assert.That(changed.Stamp).IsNotEqualTo(kept.Stamp);
        await Assert.That(stale).IsNull();
        await Assert.That(staleDelete).IsFalse();
        await Assert.That((await store.GetAsync(PostPath, comment.Id, CancellationToken.None))!.Text).IsEqualTo("Two");

        // Gone is gone: a change read before the delete doesn't bring it back.
        await Assert.That(await store.DeleteAsync(PostPath, comment.Id, CancellationToken.None, changed.Version)).IsTrue();
        await Assert.That(await store.SaveAsync(changed with { Status = CommentStatus.Approved }, CancellationToken.None)).IsNull();
        await Assert.That(await store.GetAsync(PostPath, comment.Id, CancellationToken.None)).IsNull();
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

    [Test]
    [Category("containers")]
    public async Task The_table_store_keeps_comments_per_post_and_moves_its_version()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartAsync();
        var store = new TableCommentStore(new TableServiceClient(azurite.GetConnectionString()));
        var now = new DateTimeOffset(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
        var first = new Comment(Comment.NewId(now), PostPath, "Ada", "One", null, CommentStatus.Pending, now, null, null, "hash1");
        var second = new Comment(Comment.NewId(now.AddMinutes(1)), "posts/other.md", "Bob", "Two", "Edit", CommentStatus.Approved, now.AddMinutes(1), now.AddMinutes(2), now.AddMinutes(3), "hash2");

        var empty = await store.VersionAsync(CancellationToken.None);
        await store.SaveAsync(first, CancellationToken.None);
        var afterOne = await store.VersionAsync(CancellationToken.None);
        await store.SaveAsync(second, CancellationToken.None);
        var all = await store.ListAsync(CancellationToken.None);
        var read = await store.GetAsync("posts/other.md", second.Id, CancellationToken.None);

        await Assert.That(afterOne).IsNotEqualTo(empty);
        await Assert.That(all.Select(c => c.Id)).IsEquivalentTo([first.Id, second.Id], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(read! with { Version = null }).IsEqualTo(second);
        await Assert.That(read.Version).IsNotNull().And.IsNotEmpty();

        // Saved only at the version read (F-0209): a stale copy, a second add or a delete at an old
        // version changes nothing.
        var kept = await store.GetAsync(PostPath, first.Id, CancellationToken.None);
        var approved = await store.SaveAsync(kept! with { Status = CommentStatus.Approved }, CancellationToken.None);
        await Assert.That(approved?.Version).IsNotNull().And.IsNotEqualTo(kept.Version);
        await Assert.That(await store.SaveAsync(kept with { Text = "Stale" }, CancellationToken.None)).IsNull();
        await Assert.That(await store.SaveAsync(first, CancellationToken.None)).IsNull();
        await Assert.That(await store.DeleteAsync(PostPath, first.Id, CancellationToken.None, kept.Version)).IsFalse();
        await Assert.That((await store.GetAsync(PostPath, first.Id, CancellationToken.None))!.Text).IsEqualTo("One");
        await Assert.That(await store.DeleteAsync(PostPath, first.Id, CancellationToken.None, approved!.Version)).IsTrue();
        await Assert.That(await store.DeleteAsync(PostPath, first.Id, CancellationToken.None)).IsFalse();
        await Assert.That(await store.SaveAsync(approved with { Text = "Back" }, CancellationToken.None)).IsNull();
        await Assert.That(await store.VersionAsync(CancellationToken.None)).IsNotEqualTo(afterOne);
        await Assert.That((await store.ListAsync(CancellationToken.None)).Count).IsEqualTo(1);
    }
}
