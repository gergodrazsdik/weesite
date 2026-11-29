using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// What the reaction endpoints, the analytics and the reset rely on from the reaction store, the
/// same cases against memory and Table Storage (T-0218): each post's totals by kind, never below
/// zero (F-0196), two writers at once losing no count, the events by UTC day oldest first, the
/// clean-up of old events, and the reset.
/// </summary>
internal abstract class ReactionStoreContract
{
    private const string PostA = "posts/a.md";
    private const string PostB = "posts/b.md";
    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Noon.UtcDateTime);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IReactionStore> CreateAsync();

    /// <summary>Another replica's store on the same storage: the same store in memory.</summary>
    /// <param name="store">The store.</param>
    /// <returns>The other replica's.</returns>
    protected abstract IReactionStore Replica(IReactionStore store);

    [Test]
    public async Task A_post_without_reactions_has_none()
    {
        var store = await CreateAsync();

        await Assert.That(await store.GetAsync(PostA, CancellationToken.None)).IsEqualTo(ReactionCounts.None);
    }

    [Test]
    public async Task Reactions_count_by_post_and_kind_and_each_answers_the_new_counts()
    {
        var store = await CreateAsync();

        var first = await store.AddAsync(PostA, ReactionKind.Like, 1, Noon, CancellationToken.None);
        var second = await store.AddAsync(PostA, ReactionKind.Like, 1, Noon, CancellationToken.None);
        var love = await store.AddAsync(PostA, ReactionKind.Love, 1, Noon, CancellationToken.None);
        var other = await store.AddAsync(PostB, ReactionKind.Funny, 1, Noon, CancellationToken.None);

        await Assert.That(first).IsEqualTo(ReactionCounts.None with { Like = 1 });
        await Assert.That(second).IsEqualTo(ReactionCounts.None with { Like = 2 });
        await Assert.That(love).IsEqualTo(ReactionCounts.None with { Like = 2, Love = 1 });
        await Assert.That(other).IsEqualTo(ReactionCounts.None with { Funny = 1 });
        await Assert.That(await store.GetAsync(PostA, CancellationToken.None)).IsEqualTo(love);
        await Assert.That(await Replica(store).GetAsync(PostB, CancellationToken.None)).IsEqualTo(other);
    }

    [Test]
    public async Task A_take_back_lowers_the_count_and_one_of_nothing_changes_and_records_nothing()
    {
        // F-0196: the analytics never go below zero.
        var store = await CreateAsync();
        await store.AddAsync(PostA, ReactionKind.Like, 1, Noon, CancellationToken.None);

        // Later, so the events have an order: the table's are in no order within one tick.
        var later = Noon.AddMinutes(1);
        var none = await store.AddAsync(PostA, ReactionKind.Insightful, -1, later, CancellationToken.None);
        var elsewhere = await store.AddAsync(PostB, ReactionKind.Like, -1, later, CancellationToken.None);
        var back = await store.AddAsync(PostA, ReactionKind.Like, -1, later, CancellationToken.None);
        var again = await store.AddAsync(PostA, ReactionKind.Like, -1, later, CancellationToken.None);

        await Assert.That(none).IsEqualTo(ReactionCounts.None with { Like = 1 });
        await Assert.That(elsewhere).IsEqualTo(ReactionCounts.None);
        await Assert.That(back).IsEqualTo(ReactionCounts.None);
        await Assert.That(again).IsEqualTo(ReactionCounts.None);
        await Assert.That((await EventsAsync(store, Today, Today)).Select(e => (e.Post, e.Kind, e.Delta)))
            .IsEquivalentTo([(PostA, ReactionKind.Like, 1), (PostA, ReactionKind.Like, -1)], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Two_writers_at_once_lose_no_count_and_no_event()
    {
        var store = await CreateAsync();
        var other = Replica(store);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => (i % 2 == 0 ? store : other).AddAsync(PostA, ReactionKind.Love, 1, Noon, CancellationToken.None)));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i => (i % 2 == 0 ? store : other).AddAsync(PostA, ReactionKind.Love, -1, Noon, CancellationToken.None)));

        await Assert.That(await store.GetAsync(PostA, CancellationToken.None)).IsEqualTo(ReactionCounts.None with { Love = 6 });
        await Assert.That((await EventsAsync(other, Today, Today)).Sum(e => e.Delta)).IsEqualTo(6);
        await Assert.That((await EventsAsync(other, Today, Today)).Count).IsEqualTo(14);
    }

    [Test]
    public async Task Events_read_by_UTC_day_from_the_first_to_the_last_oldest_first()
    {
        var store = await CreateAsync();

        // Across a month's end, added out of order, with a tick either side of the range; "late"
        // is the 30th at 00:30 in UTC+2, so the 29th in UTC.
        var late = new DateTimeOffset(2026, 11, 30, 0, 30, 0, TimeSpan.FromHours(2));
        var first = Noon.AddDays(-29).AddHours(-12);
        var end = Noon.AddDays(2).AddHours(12);
        var times = new[] { Noon.AddDays(3), Noon.AddDays(-30), Noon, first, Noon.AddDays(2), late, first.AddTicks(-1), end.AddTicks(-1), end };
        foreach (var (at, i) in times.Select((at, i) => (at, i)))
        {
            await store.AddAsync($"posts/p{i}.md", ReactionKind.Thanks, 1, at, CancellationToken.None);
        }

        var read = await EventsAsync(store, Today.AddDays(-29), Today.AddDays(2));

        await Assert.That(read).IsEquivalentTo(
            [
                new ReactionEvent(first, "posts/p3.md", ReactionKind.Thanks, 1),
                new ReactionEvent(Noon, "posts/p2.md", ReactionKind.Thanks, 1),
                new ReactionEvent(late, "posts/p5.md", ReactionKind.Thanks, 1),
                new ReactionEvent(Noon.AddDays(2), "posts/p4.md", ReactionKind.Thanks, 1),
                new ReactionEvent(end.AddTicks(-1), "posts/p7.md", ReactionKind.Thanks, 1),
            ],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await EventsAsync(store, Today.AddDays(1), Today.AddDays(1))).IsEmpty();
    }

    [Test]
    public async Task The_clean_up_deletes_the_events_of_days_before_one_and_keeps_the_totals()
    {
        var store = await CreateAsync();
        await store.AddAsync(PostA, ReactionKind.Like, 1, Noon.AddDays(-400), CancellationToken.None);
        await store.AddAsync(PostA, ReactionKind.Like, 1, Noon.AddDays(-2), CancellationToken.None);
        await store.AddAsync(PostA, ReactionKind.Like, 1, Noon.AddDays(-1).AddHours(-12).AddTicks(-1), CancellationToken.None);
        await store.AddAsync(PostB, ReactionKind.Love, 1, Noon.AddDays(-1), CancellationToken.None);

        var deleted = await store.CleanUpAsync(Today.AddDays(-1), CancellationToken.None);
        var again = await store.CleanUpAsync(Today.AddDays(-1), CancellationToken.None);

        await Assert.That((deleted, again)).IsEqualTo((3, 0));
        await Assert.That((await EventsAsync(store, Today.AddDays(-500), Today)).Select(e => e.Post)).IsEquivalentTo([PostB]);
        await Assert.That(await store.GetAsync(PostA, CancellationToken.None)).IsEqualTo(ReactionCounts.None with { Like = 3 });
    }

    [Test]
    public async Task Events_given_or_kept_during_a_clean_up_stay()
    {
        // Reactions come in, and the analytics read, while the daily clean-up runs: it deletes
        // only old days.
        var store = await CreateAsync();
        await store.AddAsync(PostB, ReactionKind.Like, 1, Noon.AddDays(-1), CancellationToken.None);
        var missing = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, 400), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, cancel) =>
        {
            if (i % 2 == 0)
            {
                await store.CleanUpAsync(Today.AddDays(-10), cancel);
                if ((await EventsAsync(store, Today.AddDays(-1), Today.AddDays(-1))).Count != 1)
                {
                    Interlocked.Increment(ref missing);
                }
            }
            else
            {
                await store.AddAsync($"posts/p{i}.md", ReactionKind.Like, 1, Noon, cancel);
            }
        });

        await Assert.That(missing).IsEqualTo(0);
        await Assert.That((await EventsAsync(store, Today.AddDays(-1), Today)).Count).IsEqualTo(201);
    }

    [Test]
    public async Task The_reset_deletes_every_total_and_event_and_counts_them()
    {
        // T-0166: two posts' totals and three events; a post taken back to zero keeps its row.
        var store = await CreateAsync();
        await store.AddAsync(PostA, ReactionKind.Like, 1, Noon.AddDays(-40), CancellationToken.None);
        await store.AddAsync(PostA, ReactionKind.Like, -1, Noon, CancellationToken.None);
        await store.AddAsync(PostB, ReactionKind.Love, 1, Noon, CancellationToken.None);

        var deleted = await store.ClearAsync(CancellationToken.None);

        await Assert.That(deleted).IsEqualTo(5);
        await Assert.That(await store.GetAsync(PostB, CancellationToken.None)).IsEqualTo(ReactionCounts.None);
        await Assert.That(await EventsAsync(store, Today.AddDays(-50), Today)).IsEmpty();
        await Assert.That(await store.ClearAsync(CancellationToken.None)).IsEqualTo(0);
    }

    private static async Task<List<ReactionEvent>> EventsAsync(IReactionStore store, DateOnly from, DateOnly to)
    {
        var events = new List<ReactionEvent>();
        await foreach (var e in store.ReadEventsAsync(from, to, CancellationToken.None))
        {
            events.Add(e);
        }

        return events;
    }
}

/// <summary>The reaction store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryReactionStoreTests : ReactionStoreContract
{
    /// <inheritdoc />
    protected override Task<IReactionStore> CreateAsync() => Task.FromResult<IReactionStore>(new MemoryReactionStore());

    /// <inheritdoc />
    protected override IReactionStore Replica(IReactionStore store) => store;
}

/// <summary>The reaction store's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableReactionStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableReactionStoreTests(ContractStorage storage) : ReactionStoreContract
{
    /// <inheritdoc />
    protected override async Task<IReactionStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableReactionStore(storage.Tables);
    }

    /// <inheritdoc />
    protected override IReactionStore Replica(IReactionStore store) => new TableReactionStore(storage.Tables);
}
