using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// What the visitor limits, the proof of work and the form tokens rely on from the visitor store,
/// the same cases against memory and Table Storage (T-0218): counters up to their limit, apart by
/// what, whose, window and slot, take-backs, two writers never past the limit, challenges used
/// once, and the clean-up of old days.
/// </summary>
internal abstract class VisitorStoreContract
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Today = DateOnly.FromDateTime(Noon.UtcDateTime);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IVisitorStore> CreateAsync();

    /// <summary>Another replica's store on the same storage: the same store in memory.</summary>
    /// <param name="store">The store.</param>
    /// <returns>The other replica's.</returns>
    protected abstract IVisitorStore Replica(IVisitorStore store);

    [Test]
    public async Task A_counter_counts_up_to_its_limit()
    {
        var store = await CreateAsync();

        var counted = new List<bool>();
        for (var i = 0; i < 3; i++)
        {
            counted.Add(await (i % 2 == 0 ? store : Replica(store)).TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 2, CancellationToken.None));
        }

        await Assert.That(counted).IsEquivalentTo([true, true, false], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 3, CancellationToken.None)).IsTrue();
        await Assert.That(await store.TryCountAsync("comment", "abc", Noon, CountWindow.Hour, 0, CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task Counters_are_apart_by_what_whose_window_and_slot()
    {
        var store = await CreateAsync();
        await store.TryCountAsync("posts/a.md|like", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None);

        // The day's counter is one for the whole UTC day; the hour's, one an hour.
        var others = new[]
        {
            await store.TryCountAsync("posts/b.md|like", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None),
            await store.TryCountAsync("posts/a.md|like", "def", Noon, CountWindow.Hour, 1, CancellationToken.None),
            await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddHours(1), CountWindow.Hour, 1, CancellationToken.None),
            await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddDays(1), CountWindow.Hour, 1, CancellationToken.None),
            await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddHours(-12), CountWindow.Day, 1, CancellationToken.None),
        };
        var sameHour = await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddMinutes(59), CountWindow.Hour, 1, CancellationToken.None);
        var sameDay = await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddHours(12).AddTicks(-1), CountWindow.Day, 1, CancellationToken.None);
        var nextDay = await store.TryCountAsync("posts/a.md|like", "abc", Noon.AddHours(12), CountWindow.Day, 1, CancellationToken.None);

        await Assert.That(others).IsEquivalentTo([true, true, true, true, true]);
        await Assert.That((sameHour, sameDay, nextDay)).IsEqualTo((false, false, true));
    }

    [Test]
    public async Task A_take_back_frees_a_place_and_one_from_an_empty_counter_takes_nothing()
    {
        var store = await CreateAsync();
        await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 2, CancellationToken.None);
        await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 2, CancellationToken.None);

        var full = await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 2, CancellationToken.None);
        var takenBack = await Replica(store).TryUncountAsync("contact", "abc", Noon, CountWindow.Hour, CancellationToken.None);
        var again = await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 2, CancellationToken.None);
        var down = new[]
        {
            await store.TryUncountAsync("contact", "abc", Noon, CountWindow.Hour, CancellationToken.None),
            await store.TryUncountAsync("contact", "abc", Noon, CountWindow.Hour, CancellationToken.None),
            await store.TryUncountAsync("contact", "abc", Noon, CountWindow.Hour, CancellationToken.None),
        };
        var never = await store.TryUncountAsync("reaction", "abc", Noon, CountWindow.Day, CancellationToken.None);

        await Assert.That((full, takenBack, again)).IsEqualTo((false, true, true));
        await Assert.That(down).IsEquivalentTo([true, true, false], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(never).IsFalse();
    }

    [Test]
    public async Task Two_writers_at_once_never_count_past_the_limit()
    {
        var store = await CreateAsync();
        var other = Replica(store);

        // The last place: exactly one of two gets it.
        var last = await Task.WhenAll(store.TryCountAsync("comment", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None), other.TryCountAsync("comment", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None));

        // A burst: never more than the limit. The table store refuses a writer that keeps
        // colliding (a flood), so it may count fewer.
        var burst = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? store : other).TryCountAsync("burst", "abc", Noon, CountWindow.Hour, 5, CancellationToken.None)));
        var afterBurst = 0;
        while (await store.TryCountAsync("burst", "abc", Noon, CountWindow.Hour, 5, CancellationToken.None))
        {
            afterBurst++;
        }

        await Assert.That(last.Count(c => c)).IsEqualTo(1);
        await Assert.That(burst.Count(c => c)).IsBetween(1, 5);
        await Assert.That(burst.Count(c => c) + afterBurst).IsEqualTo(5);
    }

    [Test]
    public async Task A_challenge_is_used_once_by_one_of_two_writers()
    {
        var store = await CreateAsync();
        var expires = Noon.AddMinutes(10);

        var first = await Task.WhenAll(store.TryUseChallengeAsync("c0ffee", expires, CancellationToken.None), Replica(store).TryUseChallengeAsync("c0ffee", expires, CancellationToken.None));
        var again = await store.TryUseChallengeAsync("c0ffee", expires, CancellationToken.None);
        var other = await store.TryUseChallengeAsync("decaf", expires, CancellationToken.None);

        await Assert.That(first.Count(u => u)).IsEqualTo(1);
        await Assert.That((again, other)).IsEqualTo((false, true));
    }

    [Test]
    public async Task The_clean_up_deletes_the_counters_and_challenges_of_days_before_one()
    {
        var store = await CreateAsync();

        // By UTC day: 00:30 on the 29th in UTC+2 is the 28th; a counter at its limit, one taken
        // back to nothing and a challenge each count as a row.
        var early = new DateTimeOffset(2026, 11, 29, 0, 30, 0, TimeSpan.FromHours(2));
        await store.TryCountAsync("contact", "abc", early, CountWindow.Hour, 1, CancellationToken.None);
        await store.TryCountAsync("contact", "abc", Noon.AddDays(-3), CountWindow.Day, 5, CancellationToken.None);
        await store.TryCountAsync("comment", "abc", Noon.AddDays(-3), CountWindow.Day, 5, CancellationToken.None);
        await store.TryUncountAsync("comment", "abc", Noon.AddDays(-3), CountWindow.Day, CancellationToken.None);
        await store.TryUseChallengeAsync("old", Noon.AddDays(-1), CancellationToken.None);
        await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None);
        await store.TryUseChallengeAsync("today", Noon, CancellationToken.None);

        var deleted = await store.CleanUpAsync(Today, CancellationToken.None);
        var again = await store.CleanUpAsync(Today, CancellationToken.None);

        await Assert.That((deleted, again)).IsEqualTo((4, 0));
        await Assert.That(await store.TryCountAsync("contact", "abc", early, CountWindow.Hour, 1, CancellationToken.None)).IsTrue();
        await Assert.That(await store.TryUseChallengeAsync("old", Noon.AddDays(-1), CancellationToken.None)).IsTrue();
        await Assert.That(await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None)).IsFalse();
        await Assert.That(await store.TryUseChallengeAsync("today", Noon, CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task The_reset_deletes_every_counter_and_challenge()
    {
        var store = await CreateAsync();
        await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None);
        await store.TryCountAsync("contact", "abc", Noon.AddDays(400), CountWindow.Day, 1, CancellationToken.None);
        await store.TryUseChallengeAsync("c0ffee", Noon.AddMinutes(10), CancellationToken.None);

        var deleted = await store.CleanUpAsync(DateOnly.MaxValue, CancellationToken.None);

        await Assert.That(deleted).IsEqualTo(3);
        await Assert.That(await store.TryCountAsync("contact", "abc", Noon, CountWindow.Hour, 1, CancellationToken.None)).IsTrue();
        await Assert.That(await store.TryUseChallengeAsync("c0ffee", Noon.AddMinutes(10), CancellationToken.None)).IsTrue();
    }
}

/// <summary>The visitor store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryVisitorStoreTests : VisitorStoreContract
{
    /// <inheritdoc />
    protected override Task<IVisitorStore> CreateAsync() => Task.FromResult<IVisitorStore>(new MemoryVisitorStore());

    /// <inheritdoc />
    protected override IVisitorStore Replica(IVisitorStore store) => store;
}

/// <summary>The visitor store's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableVisitorStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableVisitorStoreTests(ContractStorage storage) : VisitorStoreContract
{
    /// <inheritdoc />
    protected override async Task<IVisitorStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableVisitorStore(storage.Tables);
    }

    /// <inheritdoc />
    protected override IVisitorStore Replica(IVisitorStore store) => new TableVisitorStore(storage.Tables);
}
