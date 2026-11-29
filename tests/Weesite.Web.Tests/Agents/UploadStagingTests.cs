using Weesite.Web.Agents;

namespace Weesite.Web.Tests;

/// <summary>
/// What the files extension's uploads rely on from their staging (T-0202), the same cases against
/// memory and Blob Storage (T-0218): a target takes one write, reads back until a retry uses it,
/// stays used, and goes with the sweep.
/// </summary>
internal abstract class UploadStagingContract
{
    /// <summary>The bytes the cases stage.</summary>
    protected static readonly byte[] Notes = [.. "Notes for the upload."u8];

    /// <summary>A target ID as the app makes them.</summary>
    protected static readonly string Target = new('a', 43);

    /// <summary>Makes an empty staging.</summary>
    /// <param name="clock">The clock.</param>
    /// <returns>The staging.</returns>
    protected abstract Task<IUploadStaging> CreateAsync(TimeProvider clock);

    [Test]
    public async Task A_target_takes_one_write_and_reads_it_back()
    {
        var staging = await CreateAsync(new TestClock());

        var before = await staging.ReadAsync(Target, CancellationToken.None);
        var first = await staging.TryWriteAsync(Target, Notes, CancellationToken.None);
        var second = await staging.TryWriteAsync(Target, [1, 2, 3], CancellationToken.None);
        var read = await staging.ReadAsync(Target, CancellationToken.None);

        await Assert.That(before).IsNull();
        await Assert.That((first, second)).IsEqualTo((true, false));
        await Assert.That(read?.Used).IsFalse();
        await Assert.That(read!.Data).IsEquivalentTo(Notes, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await staging.ReadAsync(new string('b', 43), CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_used_target_keeps_that_it_was_used_without_its_bytes_and_takes_no_write()
    {
        var staging = await CreateAsync(new TestClock());
        await staging.TryWriteAsync(Target, Notes, CancellationToken.None);

        await staging.MarkUsedAsync(Target, CancellationToken.None);
        var used = await staging.ReadAsync(Target, CancellationToken.None);

        await Assert.That(used?.Used).IsTrue();
        await Assert.That(used!.Data).IsEmpty();
        await Assert.That(await staging.TryWriteAsync(Target, Notes, CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task Only_IDs_the_app_makes_name_a_target()
    {
        var staging = await CreateAsync(new TestClock());

        await Assert.That(await staging.TryWriteAsync("../index", Notes, CancellationToken.None)).IsFalse();
        await Assert.That(await staging.TryWriteAsync(new string('a', 42), Notes, CancellationToken.None)).IsFalse();
        await Assert.That(await staging.ReadAsync("../index", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task The_sweep_deletes_what_was_staged_before_the_time_it_is_given()
    {
        // The app's clock a month ahead of Blob Storage's: what was written counts by the app's
        // clock, as the sweep's times do (F-0293).
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromDays(30));
        var staging = await CreateAsync(clock);
        var used = new string('u', 43);
        await staging.TryWriteAsync(Target, Notes, CancellationToken.None);
        await staging.TryWriteAsync(used, Notes, CancellationToken.None);
        await staging.MarkUsedAsync(used, CancellationToken.None);

        await staging.SweepAsync(clock.GetUtcNow().AddMinutes(-5), CancellationToken.None);
        var keptNew = await staging.ReadAsync(Target, CancellationToken.None);
        var keptUsed = await staging.ReadAsync(used, CancellationToken.None);
        await staging.SweepAsync(clock.GetUtcNow().AddMinutes(5), CancellationToken.None);

        await Assert.That(keptNew).IsNotNull();
        await Assert.That(keptUsed).IsNotNull();
        await Assert.That(await staging.ReadAsync(Target, CancellationToken.None)).IsNull();
        await Assert.That(await staging.ReadAsync(used, CancellationToken.None)).IsNull();
        await Assert.That(await staging.TryWriteAsync(Target, Notes, CancellationToken.None)).IsTrue();
    }
}

/// <summary>The upload staging's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryUploadStagingTests : UploadStagingContract
{
    /// <inheritdoc />
    protected override Task<IUploadStaging> CreateAsync(TimeProvider clock) => Task.FromResult<IUploadStaging>(new MemoryUploadStaging(clock));
}

/// <summary>The upload staging's cases against Blob Storage (Azurite), and two replicas on one account.</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(BlobUploadStagingTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class BlobUploadStagingTests(ContractStorage storage) : UploadStagingContract
{
    /// <inheritdoc />
    protected override async Task<IUploadStaging> CreateAsync(TimeProvider clock)
    {
        await storage.EmptyAsync();
        return new BlobUploadStaging(storage.Blobs, clock);
    }

    [Test]
    public async Task Every_replica_reads_the_same_target_and_only_one_writes_it()
    {
        // T-0202: the retry may reach another replica than the transfer.
        var one = await CreateAsync(TimeProvider.System);
        var other = new BlobUploadStaging(storage.Blobs, TimeProvider.System);

        var written = await one.TryWriteAsync(Target, Notes, CancellationToken.None);
        var refused = await other.TryWriteAsync(Target, [1, 2, 3], CancellationToken.None);
        var read = await other.ReadAsync(Target, CancellationToken.None);
        await other.MarkUsedAsync(Target, CancellationToken.None);

        await Assert.That((written, refused)).IsEqualTo((true, false));
        await Assert.That(read!.Data).IsEquivalentTo(Notes, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await one.ReadAsync(Target, CancellationToken.None))?.Used).IsTrue();
    }
}
