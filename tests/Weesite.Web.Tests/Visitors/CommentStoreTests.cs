using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// What comments, moderation and the clean-up rely on from the comment store, the same cases
/// against memory and Table Storage (T-0218): a comment reads back as written, changes and deletes
/// only at the version read (F-0209), every comment in time order, and a version that moves with
/// every change, so each replica knows when to reload.
/// </summary>
internal abstract class CommentStoreContract
{
    private const string PostPath = "posts/hello-world.md";
    private const string OtherPost = "posts/other.md";
    private static readonly DateTimeOffset At = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<ICommentStore> CreateAsync();

    [Test]
    public async Task A_comment_reads_back_as_written_with_its_version()
    {
        var store = await CreateAsync();
        var plain = New(At, PostPath, "Ada", "One");
        var full = new Comment(Comment.NewId(At.AddMinutes(1)), OtherPost, "Bob", "Two", "Edit", CommentStatus.Approved, At.AddMinutes(1), At.AddMinutes(2), At.AddMinutes(3), "hash2")
        {
            By = "author",
            Revised = At.AddMinutes(4),
        };

        var saved = await store.SaveAsync(plain, CancellationToken.None);
        await store.SaveAsync(full, CancellationToken.None);
        var read = await store.GetAsync(PostPath, plain.Id, CancellationToken.None);
        var readFull = await store.GetAsync(OtherPost, full.Id, CancellationToken.None);

        await Assert.That(saved?.Version).IsNotNull().And.IsNotEmpty();
        await Assert.That(saved!.Stamp?.Length).IsEqualTo(16);
        await Assert.That(saved with { Version = null }).IsEqualTo(plain);
        await Assert.That(read).IsEqualTo(saved);
        await Assert.That(readFull! with { Version = null }).IsEqualTo(full);
        await Assert.That(await store.GetAsync(OtherPost, plain.Id, CancellationToken.None)).IsNull();
        await Assert.That(await store.GetAsync(PostPath, Comment.NewId(At), CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_new_comment_with_an_ID_in_use_is_refused()
    {
        var store = await CreateAsync();
        var comment = New(At, PostPath, "Ada", "One");
        await store.SaveAsync(comment, CancellationToken.None);

        var again = await store.SaveAsync(comment with { Text = "Other" }, CancellationToken.None);

        await Assert.That(again).IsNull();
        await Assert.That((await store.GetAsync(PostPath, comment.Id, CancellationToken.None))?.Text).IsEqualTo("One");
    }

    [Test]
    public async Task A_change_saves_only_at_the_version_read()
    {
        var store = await CreateAsync();
        var kept = await store.SaveAsync(New(At, PostPath, "Ada", "One"), CancellationToken.None);

        var changed = await store.SaveAsync(kept! with { Text = "Two", Status = CommentStatus.Approved }, CancellationToken.None);
        var stale = await store.SaveAsync(kept with { Text = "Stale" }, CancellationToken.None);
        var read = await store.GetAsync(PostPath, kept.Id, CancellationToken.None);

        await Assert.That(changed?.Version).IsNotNull().And.IsNotEqualTo(kept.Version);
        await Assert.That(changed!.Stamp).IsNotEqualTo(kept.Stamp);
        await Assert.That(stale).IsNull();
        await Assert.That(read).IsEqualTo(changed);
        await Assert.That(await store.SaveAsync(read! with { Text = "Three" }, CancellationToken.None)).IsNotNull();
    }

    [Test]
    public async Task A_delete_at_an_old_version_keeps_the_comment()
    {
        var store = await CreateAsync();
        var kept = await store.SaveAsync(New(At, PostPath, "Ada", "One"), CancellationToken.None);
        var changed = await store.SaveAsync(kept! with { Text = "Two" }, CancellationToken.None);

        var stale = await store.DeleteAsync(PostPath, kept.Id, CancellationToken.None, kept.Version);

        await Assert.That(stale).IsFalse();
        await Assert.That((await store.GetAsync(PostPath, kept.Id, CancellationToken.None))?.Text).IsEqualTo("Two");
        await Assert.That(await store.DeleteAsync(PostPath, kept.Id, CancellationToken.None, changed!.Version)).IsTrue();
        await Assert.That(await store.GetAsync(PostPath, kept.Id, CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task Gone_is_gone_a_change_read_before_the_delete_doesnt_bring_it_back()
    {
        var store = await CreateAsync();
        var kept = await store.SaveAsync(New(At, PostPath, "Ada", "One"), CancellationToken.None);

        var deleted = await store.DeleteAsync(PostPath, kept!.Id, CancellationToken.None);
        var again = await store.DeleteAsync(PostPath, kept.Id, CancellationToken.None);
        var atVersion = await store.DeleteAsync(PostPath, kept.Id, CancellationToken.None, kept.Version);
        var back = await store.SaveAsync(kept with { Status = CommentStatus.Approved }, CancellationToken.None);

        await Assert.That((deleted, again, atVersion)).IsEqualTo((true, false, false));
        await Assert.That(back).IsNull();
        await Assert.That(await store.GetAsync(PostPath, kept.Id, CancellationToken.None)).IsNull();
        await Assert.That(await store.ListAsync(CancellationToken.None)).IsEmpty();
    }

    [Test]
    public async Task Every_comment_lists_oldest_first_across_posts()
    {
        var store = await CreateAsync();
        var third = New(At.AddMinutes(2), PostPath, "Cy", "Three");
        var first = New(At, OtherPost, "Ada", "One");
        var second = New(At.AddMinutes(1), PostPath, "Bob", "Two");
        foreach (var comment in new[] { third, first, second })
        {
            await store.SaveAsync(comment, CancellationToken.None);
        }

        var listed = await store.ListAsync(CancellationToken.None);

        await Assert.That(listed.Select(c => c.Id)).IsEquivalentTo([first.Id, second.Id, third.Id], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(listed.Select(c => c.Post)).IsEquivalentTo([OtherPost, PostPath, PostPath], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(listed.All(c => !string.IsNullOrEmpty(c.Version))).IsTrue();
    }

    [Test]
    public async Task The_version_moves_with_every_add_change_and_delete_and_only_then()
    {
        var store = await CreateAsync();
        var empty = await store.VersionAsync(CancellationToken.None);
        var kept = await store.SaveAsync(New(At, PostPath, "Ada", "One"), CancellationToken.None);
        var added = await store.VersionAsync(CancellationToken.None);
        var unchanged = await store.VersionAsync(CancellationToken.None);
        var changed = await store.SaveAsync(kept! with { Status = CommentStatus.Approved }, CancellationToken.None);
        var approved = await store.VersionAsync(CancellationToken.None);
        await store.SaveAsync(kept with { Text = "Stale" }, CancellationToken.None);
        var refused = await store.VersionAsync(CancellationToken.None);
        await store.DeleteAsync(PostPath, kept.Id, CancellationToken.None, changed!.Version);
        var deleted = await store.VersionAsync(CancellationToken.None);

        await Assert.That(new[] { empty, added, approved, deleted }.Distinct().Count()).IsEqualTo(4);
        await Assert.That(unchanged).IsEqualTo(added);
        await Assert.That(refused).IsEqualTo(approved);
    }

    private static Comment New(DateTimeOffset at, string post, string name, string text) =>
        new(Comment.NewId(at), post, name, text, null, CommentStatus.Pending, at, null, null, SecretHash.Of(name));
}

/// <summary>The comment store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryCommentStoreTests : CommentStoreContract
{
    /// <inheritdoc />
    protected override Task<ICommentStore> CreateAsync() => Task.FromResult<ICommentStore>(new MemoryCommentStore());
}

/// <summary>The comment store's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableCommentStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableCommentStoreTests(ContractStorage storage) : CommentStoreContract
{
    /// <inheritdoc />
    protected override async Task<ICommentStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableCommentStore(storage.Tables);
    }
}
