using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// What the audit page, its month view, the export and the reset rely on from the audit log, the
/// same cases against memory and Table Storage (T-0218): newest first, a time range across
/// months, entries that are written whatever happens to the request, and the reset.
/// </summary>
internal abstract class AuditLogContract
{
    /// <summary>Makes an empty log.</summary>
    /// <param name="clock">The clock the log reads "now" from.</param>
    /// <returns>The log.</returns>
    protected abstract Task<IAuditLog> CreateAsync(TimeProvider clock);

    [Test]
    public async Task An_entry_reads_back_as_written()
    {
        var clock = new TestClock();
        var log = await CreateAsync(clock);
        var with = new AuditEntry(clock.GetUtcNow().AddMinutes(-2), "boss@example.com", "editor-added", "writer@example.com");
        var without = new AuditEntry(clock.GetUtcNow().AddMinutes(-1), "boss@example.com", "sign-in");

        await log.WriteAsync(with, CancellationToken.None);
        await log.WriteAsync(without, CancellationToken.None);

        await Assert.That(await log.LatestAsync(10, CancellationToken.None)).IsEquivalentTo([without, with], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_latest_are_newest_first_by_time_and_as_many_as_asked()
    {
        var clock = new TestClock();
        var log = await CreateAsync(clock);
        var now = clock.GetUtcNow();

        // Written out of time order, as two requests finishing at once can.
        await log.WriteAsync(new AuditEntry(now.AddMinutes(-2), "boss@example.com", "second"), CancellationToken.None);
        await log.WriteAsync(new AuditEntry(now.AddMinutes(-3), "boss@example.com", "first"), CancellationToken.None);
        await log.WriteAsync(new AuditEntry(now.AddMinutes(-1), "boss@example.com", "third"), CancellationToken.None);

        await Assert.That((await log.LatestAsync(2, CancellationToken.None)).Select(e => e.Action))
            .IsEquivalentTo(["third", "second"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await log.LatestAsync(10, CancellationToken.None)).Select(e => e.Action))
            .IsEquivalentTo(["third", "second", "first"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task The_latest_reach_back_across_months()
    {
        var clock = new TestClock();
        var log = await CreateAsync(clock);
        var now = clock.GetUtcNow();
        await log.WriteAsync(new AuditEntry(now.AddMonths(-3), "boss@example.com", "older"), CancellationToken.None);
        await log.WriteAsync(new AuditEntry(now.AddMonths(-1), "boss@example.com", "old"), CancellationToken.None);
        await log.WriteAsync(new AuditEntry(now.AddMinutes(-1), "boss@example.com", "new"), CancellationToken.None);

        await Assert.That((await log.LatestAsync(10, CancellationToken.None)).Select(e => e.Action))
            .IsEquivalentTo(["new", "old", "older"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_range_reads_across_months_newest_first_from_its_start_to_before_its_end()
    {
        var log = await CreateAsync(new TestClock());
        var march = new DateTimeOffset(2025, 3, 31, 23, 0, 0, TimeSpan.Zero);
        foreach (var (at, action) in new[] { (march.AddHours(-2), "before"), (march, "march"), (march.AddHours(2), "april"), (march.AddDays(30), "end"), (march.AddDays(31), "may") })
        {
            await log.WriteAsync(new AuditEntry(at, "boss@example.com", action), CancellationToken.None);
        }

        var range = await ReadAsync(log, march, march.AddDays(30));
        var empty = await ReadAsync(log, march.AddDays(30), march);

        await Assert.That(range).IsEquivalentTo(["april", "march"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(empty).IsEmpty();
    }

    [Test]
    public async Task An_entry_is_written_when_the_request_has_gone()
    {
        // F-0248: what it records has happened, so a closed tab (a cancelled request) doesn't stop it.
        var clock = new TestClock();
        var log = await CreateAsync(clock);
        using var closed = new CancellationTokenSource();
        await closed.CancelAsync();

        await log.WriteAsync(new AuditEntry(clock.GetUtcNow(), "boss@example.com", "editor-removed"), closed.Token);

        await Assert.That((await log.LatestAsync(10, CancellationToken.None)).Select(e => e.Action)).IsEquivalentTo(["editor-removed"]);
    }

    [Test]
    public async Task The_reset_deletes_every_entry_across_months_and_counts_them()
    {
        // T-0167: the reset's "Audit log".
        var clock = new TestClock();
        var log = await CreateAsync(clock);
        var now = clock.GetUtcNow();
        foreach (var at in new[] { now, now.AddMonths(-1), now.AddYears(-2) })
        {
            await log.WriteAsync(new AuditEntry(at, "boss@example.com", "sign-in"), CancellationToken.None);
        }

        await Assert.That(await log.ClearAsync(CancellationToken.None)).IsEqualTo(3);
        await Assert.That(await log.LatestAsync(10, CancellationToken.None)).IsEmpty();
        await Assert.That(await ReadAsync(log, now.AddYears(-3), now.AddDays(1))).IsEmpty();
        await Assert.That(await log.ClearAsync(CancellationToken.None)).IsEqualTo(0);
    }

    private static async Task<List<string>> ReadAsync(IAuditLog log, DateTimeOffset from, DateTimeOffset to)
    {
        var actions = new List<string>();
        await foreach (var entry in log.ReadAsync(from, to, CancellationToken.None))
        {
            actions.Add(entry.Action);
        }

        return actions;
    }
}

/// <summary>The audit log's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryAuditLogTests : AuditLogContract
{
    /// <inheritdoc />
    protected override Task<IAuditLog> CreateAsync(TimeProvider clock) => Task.FromResult<IAuditLog>(new MemoryAuditLog());
}

/// <summary>The audit log's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableAuditLogTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableAuditLogTests(ContractStorage storage) : AuditLogContract
{
    /// <inheritdoc />
    protected override async Task<IAuditLog> CreateAsync(TimeProvider clock)
    {
        await storage.EmptyAsync();
        return new TableAuditLog(storage.Tables, clock, NullLogger<TableAuditLog>.Instance);
    }
}
