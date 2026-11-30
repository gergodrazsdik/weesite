using Weesite.Web.Agents;

namespace Weesite.Web.Tests;

/// <summary>
/// What the files extension's uploads rely on from their staging (T-0202), the same cases against
/// memory and Blob Storage (T-0218): a target is claimed once before its bytes are read (F-0319),
/// takes one write, reads back until a retry uses it, stays used, and goes with the sweep.
/// </summary>
internal abstract class UploadStagingContract
{
    /// <summary>The bytes the cases stage.</summary>
    protected static readonly byte[] Notes = [.. "Notes for the upload."u8];

    /// <summary>A target ID as the app makes them.</summary>
    protected static readonly string Target = new('a', 43);

    // A claim no transfer was given: an ETag as Blob Storage writes them.
    private const string OtherClaim = "\"0x8DC0FFEE0000000\"";

    /// <summary>Makes an empty staging.</summary>
    /// <param name="clock">The clock.</param>
    /// <returns>The staging.</returns>
    protected abstract Task<IUploadStaging> CreateAsync(TimeProvider clock);

    /// <summary>Claims a target and writes its bytes, as a transfer does.</summary>
    /// <param name="staging">The staging.</param>
    /// <param name="target">The target's ID.</param>
    /// <param name="data">The bytes.</param>
    /// <returns>False when the target was claimed or written already.</returns>
    protected static async Task<bool> StageAsync(IUploadStaging staging, string target, byte[] data) =>
        await staging.TryClaimAsync(target, CancellationToken.None) is { } claim
        && await staging.TryWriteAsync(target, claim, data, CancellationToken.None);

    [Test]
    public async Task A_target_takes_one_write_and_reads_it_back()
    {
        var staging = await CreateAsync(new TestClock());

        var before = await staging.ReadAsync(Target, CancellationToken.None);
        var first = await StageAsync(staging, Target, Notes);
        var second = await StageAsync(staging, Target, [1, 2, 3]);
        var read = await staging.ReadAsync(Target, CancellationToken.None);

        await Assert.That(before).IsNull();
        await Assert.That((first, second)).IsEqualTo((true, false));
        await Assert.That(read?.Used).IsFalse();
        await Assert.That(read!.Data).IsEquivalentTo(Notes, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await staging.ReadAsync(new string('b', 43), CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_target_is_claimed_once_before_its_bytes_come_and_given_back_when_they_dont()
    {
        // F-0319: a second transfer to a target is refused before it reads its body.
        var staging = await CreateAsync(new TestClock());

        var claim = await staging.TryClaimAsync(Target, CancellationToken.None);
        var second = await staging.TryClaimAsync(Target, CancellationToken.None);
        var whileClaimed = await staging.ReadAsync(Target, CancellationToken.None);
        var notTheClaim = await staging.TryWriteAsync(Target, OtherClaim, Notes, CancellationToken.None);
        await staging.ReleaseAsync(Target, OtherClaim, CancellationToken.None);
        var stillClaimed = await staging.TryClaimAsync(Target, CancellationToken.None);
        await staging.ReleaseAsync(Target, claim!, CancellationToken.None);
        var again = await staging.TryClaimAsync(Target, CancellationToken.None);
        var written = await staging.TryWriteAsync(Target, again!, Notes, CancellationToken.None);
        var writtenTwice = await staging.TryWriteAsync(Target, again!, [1, 2, 3], CancellationToken.None);
        await staging.ReleaseAsync(Target, again!, CancellationToken.None);

        await Assert.That(claim).IsNotNull();
        await Assert.That(second).IsNull();
        await Assert.That(whileClaimed).IsNull();
        await Assert.That(notTheClaim).IsFalse();
        await Assert.That(stillClaimed).IsNull();
        await Assert.That(again).IsNotNull();
        await Assert.That((written, writtenTwice)).IsEqualTo((true, false));
        await Assert.That((await staging.ReadAsync(Target, CancellationToken.None))!.Data).IsEquivalentTo(Notes, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await staging.TryClaimAsync(Target, CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_used_target_keeps_that_it_was_used_without_its_bytes_and_takes_no_write()
    {
        var staging = await CreateAsync(new TestClock());
        await StageAsync(staging, Target, Notes);

        await staging.MarkUsedAsync(Target, CancellationToken.None);
        var used = await staging.ReadAsync(Target, CancellationToken.None);

        await Assert.That(used?.Used).IsTrue();
        await Assert.That(used!.Data).IsEmpty();
        await Assert.That(await StageAsync(staging, Target, Notes)).IsFalse();
    }

    [Test]
    public async Task Only_IDs_the_app_makes_name_a_target()
    {
        var staging = await CreateAsync(new TestClock());

        await Assert.That(await staging.TryClaimAsync("../index", CancellationToken.None)).IsNull();
        await Assert.That(await staging.TryClaimAsync(new string('a', 42), CancellationToken.None)).IsNull();
        await Assert.That(await staging.TryWriteAsync("../index", "claim", Notes, CancellationToken.None)).IsFalse();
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
        var claimed = new string('c', 43);
        await StageAsync(staging, Target, Notes);
        await StageAsync(staging, used, Notes);
        await staging.MarkUsedAsync(used, CancellationToken.None);
        await staging.TryClaimAsync(claimed, CancellationToken.None);

        await staging.SweepAsync(clock.GetUtcNow().AddMinutes(-5), CancellationToken.None);
        var keptNew = await staging.ReadAsync(Target, CancellationToken.None);
        var keptUsed = await staging.ReadAsync(used, CancellationToken.None);
        var keptClaim = await staging.TryClaimAsync(claimed, CancellationToken.None);
        await staging.SweepAsync(clock.GetUtcNow().AddMinutes(5), CancellationToken.None);

        await Assert.That(keptNew).IsNotNull();
        await Assert.That(keptUsed).IsNotNull();
        await Assert.That(keptClaim).IsNull();
        await Assert.That(await staging.ReadAsync(Target, CancellationToken.None)).IsNull();
        await Assert.That(await staging.ReadAsync(used, CancellationToken.None)).IsNull();
        await Assert.That(await StageAsync(staging, Target, Notes)).IsTrue();
        await Assert.That(await staging.TryClaimAsync(claimed, CancellationToken.None)).IsNotNull();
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
    public async Task Every_replica_reads_the_same_target_and_only_one_claims_it()
    {
        // T-0202: the retry may reach another replica than the transfer; F-0319: so may a second transfer.
        var one = await CreateAsync(TimeProvider.System);
        var other = new BlobUploadStaging(storage.Blobs, TimeProvider.System);

        var claim = await one.TryClaimAsync(Target, CancellationToken.None);
        var refused = await other.TryClaimAsync(Target, CancellationToken.None);
        var written = await one.TryWriteAsync(Target, claim!, Notes, CancellationToken.None);
        var read = await other.ReadAsync(Target, CancellationToken.None);
        await other.MarkUsedAsync(Target, CancellationToken.None);

        await Assert.That(refused).IsNull();
        await Assert.That(written).IsTrue();
        await Assert.That(read!.Data).IsEquivalentTo(Notes, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await one.ReadAsync(Target, CancellationToken.None))?.Used).IsTrue();
    }
}
