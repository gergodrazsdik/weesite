using Azure.Data.Tables;
using Weesite.Web.Analytics;

namespace Weesite.Web.Tests;

/// <summary>
/// What the page view writer, the analytics, the visitor hashes and the clean-up rely on from the
/// page view store, the same cases against memory and Table Storage (T-0218): a view reads back
/// as written, by UTC day oldest first, many to a day, from two writers at once, the day's salt
/// the same for every replica, and the clean-up of old views and salts, the reset's included.
/// </summary>
internal abstract class PageViewStoreContract
{
    private static readonly DateTimeOffset Noon = new(2026, 11, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Day = DateOnly.FromDateTime(Noon.UtcDateTime);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IPageViewStore> CreateAsync();

    /// <summary>Another replica's store on the same storage: the same store in memory.</summary>
    /// <param name="store">The store.</param>
    /// <returns>The other replica's.</returns>
    protected abstract IPageViewStore Replica(IPageViewStore store);

    [Test]
    public async Task A_view_reads_back_as_written()
    {
        var store = await CreateAsync();
        var views = new[]
        {
            new PageView(Noon, "/blog/hello-world", "news.example", ClientKind.Browser, null, "0123456789abcdef", "NL"),
            new PageView(Noon.AddMinutes(1), "/", null, ClientKind.Agent, "GPTBot", "fedcba9876543210"),
            new PageView(Noon.AddMinutes(2), "/about.md", null, ClientKind.Bot, "Googlebot", "00112233445566778"),
        };

        await store.AddAsync(views, CancellationToken.None);

        await Assert.That(await ReadAsync(Replica(store), Day, Day)).IsEquivalentTo(views, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await ReadAsync(store, Day.AddDays(1), Day.AddDays(2))).IsEmpty();
    }

    [Test]
    public async Task Views_read_by_UTC_day_from_the_first_to_the_last_oldest_first()
    {
        var store = await CreateAsync();

        // Across a month's end, out of order and in two batches, with a tick either side of the
        // range; "late" is the 1st at 00:30 in UTC+2, so October's last day in UTC.
        var first = new DateTimeOffset(2026, 10, 30, 0, 0, 0, TimeSpan.Zero);
        var end = new DateTimeOffset(2026, 11, 2, 0, 0, 0, TimeSpan.Zero);
        var late = new DateTimeOffset(2026, 11, 1, 0, 30, 0, TimeSpan.FromHours(2));
        var times = new[] { end.AddTicks(-1), first.AddTicks(-1), late, first.AddHours(1), end, first, end.AddHours(-1) };
        await store.AddAsync([.. times[..3].Select((at, i) => View(at, $"/p{i}"))], CancellationToken.None);
        await store.AddAsync([.. times[3..].Select((at, i) => View(at, $"/p{i + 3}"))], CancellationToken.None);

        var read = await ReadAsync(store, DateOnly.FromDateTime(first.UtcDateTime), DateOnly.FromDateTime(end.UtcDateTime).AddDays(-1));

        await Assert.That(read.Select(v => v.Path)).IsEquivalentTo(["/p5", "/p3", "/p2", "/p6", "/p0"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(read.Select(v => v.At)).IsEquivalentTo([first, first.AddHours(1), late, end.AddHours(-1), end.AddTicks(-1)], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_day_holds_more_views_than_one_write_takes()
    {
        // A table transaction holds 100 rows of one day.
        var store = await CreateAsync();
        var views = Enumerable.Range(0, 250).Select(i => View(Noon.AddSeconds(i), $"/p{i}"))
            .Concat(Enumerable.Range(0, 3).Select(i => View(Noon.AddDays(1).AddSeconds(i), $"/next{i}")))
            .ToList();

        await store.AddAsync(views, CancellationToken.None);

        await Assert.That((await ReadAsync(store, Day, Day)).Select(v => v.Path)).IsEquivalentTo(views[..250].Select(v => v.Path), TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await ReadAsync(store, Day, Day.AddDays(1))).Count).IsEqualTo(253);
    }

    [Test]
    public async Task Two_writers_at_once_lose_no_view()
    {
        var store = await CreateAsync();
        var other = Replica(store);

        await Task.WhenAll(Enumerable.Range(0, 20).Select(i => (i % 2 == 0 ? store : other).AddAsync([View(Noon.AddSeconds(i), $"/a{i}"), View(Noon.AddSeconds(i), $"/b{i}")], CancellationToken.None)));

        await Assert.That((await ReadAsync(store, Day, Day)).Count).IsEqualTo(40);
    }

    [Test]
    public async Task Views_written_or_kept_during_a_clean_up_stay()
    {
        // The writer adds while the daily clean-up runs: the clean-up deletes only old days.
        var store = await CreateAsync();
        await store.AddAsync([View(Noon.AddDays(-1), "/kept")], CancellationToken.None);
        var missing = 0;

        await Parallel.ForEachAsync(Enumerable.Range(0, 400), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, cancel) =>
        {
            if (i % 4 == 0)
            {
                await store.CleanUpAsync(Day.AddDays(-10), Day.AddDays(-10), cancel);
                if ((await ReadAsync(store, Day.AddDays(-1), Day.AddDays(-1))).Count != 1)
                {
                    Interlocked.Increment(ref missing);
                }
            }
            else
            {
                await store.AddAsync([View(Noon.AddSeconds(i), $"/p{i}")], cancel);
            }
        });

        await Assert.That(missing).IsEqualTo(0);
        await Assert.That((await ReadAsync(store, Day.AddDays(-1), Day)).Count).IsEqualTo(301);
    }

    [Test]
    public async Task A_days_salt_is_32_bytes_the_same_for_every_replica_and_another_the_next_day()
    {
        var store = await CreateAsync();
        var other = Replica(store);

        // Two replicas asking for a new day's salt at once get the same one.
        var first = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? store : other).SaltAsync(Day, CancellationToken.None)));
        var next = await store.SaltAsync(Day.AddDays(1), CancellationToken.None);

        await Assert.That(first[0].Length).IsEqualTo(32);
        foreach (var salt in first)
        {
            await Assert.That(salt).IsEquivalentTo(first[0], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        }

        await Assert.That(await other.SaltAsync(Day, CancellationToken.None)).IsEquivalentTo(first[0], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(next.Length).IsEqualTo(32);
        await Assert.That(next).IsNotEquivalentTo(first[0]);
    }

    [Test]
    public async Task The_clean_up_deletes_views_and_salts_of_days_before_their_own_firsts()
    {
        var store = await CreateAsync();
        await store.AddAsync(
            [
                View(Noon.AddDays(-400), "/older"),
                View(Noon.AddDays(-30).AddHours(-12).AddTicks(-1), "/old"),
                View(Noon.AddDays(-30).AddHours(-12), "/kept"),
                View(Noon, "/new"),
            ],
            CancellationToken.None);
        var oldSalt = await store.SaltAsync(Day.AddDays(-2), CancellationToken.None);
        var keptSalt = await store.SaltAsync(Day.AddDays(-1), CancellationToken.None);

        var deleted = await store.CleanUpAsync(Day.AddDays(-30), Day.AddDays(-1), CancellationToken.None);
        var again = await store.CleanUpAsync(Day.AddDays(-30), Day.AddDays(-1), CancellationToken.None);

        await Assert.That((deleted, again)).IsEqualTo((2, 0));
        await Assert.That((await ReadAsync(store, Day.AddDays(-500), Day)).Select(v => v.Path)).IsEquivalentTo(["/kept", "/new"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await store.SaltAsync(Day.AddDays(-2), CancellationToken.None)).IsNotEquivalentTo(oldSalt);
        await Assert.That(await Replica(store).SaltAsync(Day.AddDays(-1), CancellationToken.None)).IsEquivalentTo(keptSalt, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_reset_deletes_every_view_and_keeps_the_days_salt()
    {
        // T-0166: the reset cleans up to the end of time, and keeps today's salt.
        var store = await CreateAsync();
        await store.AddAsync([View(Noon.AddDays(-40), "/old"), View(Noon, "/today"), View(Noon.AddDays(400), "/later")], CancellationToken.None);
        var salt = await store.SaltAsync(Day, CancellationToken.None);

        var deleted = await store.CleanUpAsync(DateOnly.MaxValue, Day, CancellationToken.None);

        await Assert.That(deleted).IsEqualTo(3);
        await Assert.That(await ReadAsync(store, Day.AddDays(-50), Day.AddDays(500))).IsEmpty();
        await Assert.That(await store.SaltAsync(Day, CancellationToken.None)).IsEquivalentTo(salt, TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    /// <summary>Reads a range of days.</summary>
    /// <param name="store">The store.</param>
    /// <param name="from">The first day.</param>
    /// <param name="to">The last day.</param>
    /// <returns>The views.</returns>
    protected static async Task<List<PageView>> ReadAsync(IPageViewStore store, DateOnly from, DateOnly to)
    {
        var views = new List<PageView>();
        await foreach (var view in store.ReadAsync(from, to, CancellationToken.None))
        {
            views.Add(view);
        }

        return views;
    }

    /// <summary>A person's view of a page.</summary>
    /// <param name="at">When.</param>
    /// <param name="path">The page.</param>
    /// <returns>The view.</returns>
    protected static PageView View(DateTimeOffset at, string path) => new(at, path, null, ClientKind.Browser, null, "0123456789abcdef");
}

/// <summary>The page view store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryPageViewStoreTests : PageViewStoreContract
{
    /// <inheritdoc />
    protected override Task<IPageViewStore> CreateAsync() => Task.FromResult<IPageViewStore>(new MemoryPageViewStore());

    /// <inheritdoc />
    protected override IPageViewStore Replica(IPageViewStore store) => store;
}

/// <summary>
/// The page view store's cases against Table Storage (Azurite), and what only the table store
/// does: rows from before countries, and the finished days kept in memory (F-0202).
/// </summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TablePageViewStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TablePageViewStoreTests(ContractStorage storage) : PageViewStoreContract
{
    /// <inheritdoc />
    protected override async Task<IPageViewStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TablePageViewStore(storage.Tables);
    }

    /// <inheritdoc />
    protected override IPageViewStore Replica(IPageViewStore store) => new TablePageViewStore(storage.Tables);

    [Test]
    public async Task Rows_from_before_countries_read_without_one()
    {
        // A row written before T-0143 has no Country column.
        var store = await CreateAsync();
        var at = new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero);
        await store.AddAsync([new PageView(at, "/new", null, ClientKind.Browser, null, "0123456789abcdef", "NL")], CancellationToken.None);
        await storage.Tables.GetTableClient("pageviews").AddEntityAsync(new TableEntity("2026-11-10", "0-old")
        {
            ["At"] = at,
            ["Path"] = "/old",
            ["Kind"] = "Browser",
            ["Visitor"] = "fedcba9876543210",
        });

        var views = await ReadAsync(store, new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 10));

        await Assert.That(views.Single(v => v.Path == "/new").Country).IsEqualTo("NL");
        await Assert.That(views.Single(v => v.Path == "/old").Country).IsNull();
    }

    [Test]
    public async Task Finished_days_are_kept_for_a_few_minutes_and_today_and_yesterday_read_fresh()
    {
        await storage.EmptyAsync();
        var clock = new TestClock();
        var store = new TablePageViewStore(storage.Tables, clock);
        var other = new TablePageViewStore(storage.Tables, clock);
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        PageView On(DateOnly day, string path) => View(new DateTimeOffset(day.ToDateTime(new TimeOnly(path.EndsWith("-2", StringComparison.Ordinal) ? 1 : 0, 0)), TimeSpan.Zero), path);

        await store.AddAsync([On(today.AddDays(-3), "/old"), On(today.AddDays(-1), "/yesterday"), On(today, "/today")], CancellationToken.None);
        var first = await ReadAsync(store, today.AddDays(-3), today);

        // Written after the first read: another replica would see them; this one keeps the
        // finished day it read for a few minutes, and reads yesterday and today again (F-0202).
        await other.AddAsync([On(today.AddDays(-3), "/old-2"), On(today.AddDays(-1), "/yesterday-2"), On(today, "/today-2")], CancellationToken.None);
        var second = await ReadAsync(store, today.AddDays(-3), today);
        var fresh = await ReadAsync(other, today.AddDays(-3), today);

        await Assert.That(first.Select(v => v.Path)).IsEquivalentTo(["/old", "/yesterday", "/today"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(second.Select(v => v.Path)).IsEquivalentTo(["/old", "/yesterday", "/yesterday-2", "/today", "/today-2"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(fresh.Count).IsEqualTo(6);

        // After the few minutes, this one reads the finished day again (F-0222: the expiry follows the clock).
        clock.Advance(TimeSpan.FromMinutes(4));
        var stillKept = await ReadAsync(store, today.AddDays(-3), today.AddDays(-3));
        clock.Advance(TimeSpan.FromMinutes(2));
        var readAgain = await ReadAsync(store, today.AddDays(-3), today.AddDays(-3));
        await Assert.That(stillKept.Count).IsEqualTo(1);
        await Assert.That(readAgain.Count).IsEqualTo(2);
    }
}
