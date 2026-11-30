using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// What the digest sender relies on from the digests' state, the same cases against memory and
/// Table Storage (T-0218): one write wins at a version, so one replica claims a digest, and the
/// recipients a digest still owes are kept (F-0231).
/// </summary>
internal abstract class DigestStateStoreContract
{
    /// <summary>The time the cases write.</summary>
    protected static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IDigestStateStore> CreateAsync();

    [Test]
    public async Task Of_two_replicas_writing_the_first_state_only_one_wins()
    {
        var store = await CreateAsync();

        var none = await store.GetAsync("messages", CancellationToken.None);
        var first = await store.TrySetAsync("messages", new DigestState(Now, Now, null), CancellationToken.None);
        var second = await store.TrySetAsync("messages", new DigestState(Now.AddMinutes(1), Now, null), CancellationToken.None);
        var read = await store.GetAsync("messages", CancellationToken.None);

        await Assert.That(none).IsNull();
        await Assert.That(first).IsNotNull().And.IsNotEmpty();
        await Assert.That(second).IsNull();
        await Assert.That(read).IsEqualTo(new DigestState(Now, Now, first));
    }

    [Test]
    public async Task A_state_is_written_only_at_the_version_read()
    {
        var store = await CreateAsync();
        var first = await store.TrySetAsync("messages", new DigestState(Now, Now, null), CancellationToken.None);

        var next = await store.TrySetAsync("messages", new DigestState(Now.AddHours(1), Now.AddHours(1), first), CancellationToken.None);
        var stale = await store.TrySetAsync("messages", new DigestState(Now.AddHours(2), Now.AddHours(2), first), CancellationToken.None);
        var read = await store.GetAsync("messages", CancellationToken.None);

        await Assert.That(next).IsNotNull().And.IsNotEqualTo(first);
        await Assert.That(stale).IsNull();
        await Assert.That(read).IsEqualTo(new DigestState(Now.AddHours(1), Now.AddHours(1), next));
    }

    [Test]
    public async Task Each_digest_has_a_state_of_its_own()
    {
        var store = await CreateAsync();

        var messages = await store.TrySetAsync("messages", new DigestState(Now, Now, null), CancellationToken.None);
        var comments = await store.TrySetAsync("comments", new DigestState(Now.AddHours(-1), Now.AddHours(-1), null), CancellationToken.None);

        await Assert.That(messages).IsNotNull();
        await Assert.That(comments).IsNotNull();
        await Assert.That((await store.GetAsync("messages", CancellationToken.None))?.Until).IsEqualTo(Now);
        await Assert.That((await store.GetAsync("comments", CancellationToken.None))?.Until).IsEqualTo(Now.AddHours(-1));
    }

    [Test]
    public async Task The_recipients_still_owed_and_where_their_range_starts_are_kept()
    {
        // F-0231: a digest whose sends failed for some recipients sends them alone later.
        var store = await CreateAsync();
        var after = Now.AddHours(-1);
        var owing = await store.TrySetAsync("comments", new DigestState(Now, Now, null) { Owed = ["a@example.com", "b@example.com"], OwedAfter = after }, CancellationToken.None);
        var read = await store.GetAsync("comments", CancellationToken.None);
        var cleared = await store.TrySetAsync("comments", read! with { Owed = [] }, CancellationToken.None);
        var done = await store.GetAsync("comments", CancellationToken.None);

        await Assert.That(owing).IsNotNull();
        await Assert.That(read.Owed).IsEquivalentTo(["a@example.com", "b@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(read.OwedAfter).IsEqualTo(after);
        await Assert.That(cleared).IsNotNull();
        await Assert.That(done!.Owed).IsEmpty();
        await Assert.That(done.Until).IsEqualTo(Now);
    }

    [Test]
    public async Task When_a_replica_sending_the_owed_mails_last_wrote_is_kept_until_it_says_it_s_done()
    {
        // F-0316: another replica takes the owed mails over only once the sending one is gone.
        var store = await CreateAsync();
        var sending = Now.AddSeconds(30);
        await store.TrySetAsync("comments", new DigestState(Now, Now, null) { Owed = ["a@example.com"], OwedAfter = Now.AddHours(-1), SendingAt = sending }, CancellationToken.None);
        var read = await store.GetAsync("comments", CancellationToken.None);
        await store.TrySetAsync("comments", read! with { SendingAt = null }, CancellationToken.None);
        var done = await store.GetAsync("comments", CancellationToken.None);

        await Assert.That(read.SendingAt).IsEqualTo(sending);
        await Assert.That(done!.SendingAt).IsNull();
        await Assert.That(done.Owed).IsEquivalentTo(["a@example.com"]);
    }
}

/// <summary>The digest state's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryDigestStateStoreTests : DigestStateStoreContract
{
    /// <inheritdoc />
    protected override Task<IDigestStateStore> CreateAsync() => Task.FromResult<IDigestStateStore>(new MemoryDigestStateStore());
}

/// <summary>The digest state's cases against Table Storage (Azurite), beside the visitor counters.</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableDigestStateStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableDigestStateStoreTests(ContractStorage storage) : DigestStateStoreContract
{
    /// <inheritdoc />
    protected override async Task<IDigestStateStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableDigestStateStore(storage.Tables);
    }

    [Test]
    public async Task The_counters_clean_up_leaves_the_state_alone()
    {
        // The state is in the counters' table, under a name rather than a date.
        var store = await CreateAsync();
        await store.TrySetAsync("messages", new DigestState(Now, Now, null), CancellationToken.None);

        await new TableVisitorStore(storage.Tables).CleanUpAsync(DateOnly.FromDateTime(Now.UtcDateTime.AddDays(10)), CancellationToken.None);

        await Assert.That(await store.GetAsync("messages", CancellationToken.None)).IsNotNull();
    }
}
