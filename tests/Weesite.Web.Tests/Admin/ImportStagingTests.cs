using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// What the backup import relies on from its staging (T-0051), the same cases against memory and
/// Blob Storage (T-0218): an upload reads back whole and seekable until it's deleted, uploads a day
/// old go at the next upload, and the reset clears what's waiting (T-0167).
/// </summary>
internal abstract class ImportStagingContract
{
    private static readonly byte[] Zip = [.. "PK\u0003\u0004 a backup"u8, .. Enumerable.Range(0, 5000).Select(i => (byte)i)];

    /// <summary>Makes an empty staging.</summary>
    /// <param name="clock">The clock it reads the uploads' ages against.</param>
    /// <returns>The staging.</returns>
    protected abstract Task<IImportStaging> CreateAsync(TimeProvider clock);

    [Test]
    public async Task An_upload_reads_back_whole_and_seekable_until_it_is_deleted()
    {
        var staging = await CreateAsync(new TestClock());
        using var upload = new MemoryStream(Zip);

        var id = await staging.SaveAsync(upload, CancellationToken.None);
        var first = await ReadAsync(staging, id);
        var second = await ReadAsync(staging, id);
        await staging.DeleteAsync(id, CancellationToken.None);

        await Assert.That(ImportIds.IsValid(id)).IsTrue();
        await Assert.That(first).IsEquivalentTo(Zip, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(second).IsEquivalentTo(Zip, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await staging.OpenAsync(id, CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task Uploads_are_apart_and_an_unknown_ID_finds_nothing()
    {
        var staging = await CreateAsync(new TestClock());
        using var one = new MemoryStream(Zip);
        using var two = new MemoryStream([1, 2, 3]);

        var first = await staging.SaveAsync(one, CancellationToken.None);
        var second = await staging.SaveAsync(two, CancellationToken.None);
        await staging.DeleteAsync(ImportIds.New(), CancellationToken.None);
        await staging.DeleteAsync("../not-an-id", CancellationToken.None);

        await Assert.That(first).IsNotEqualTo(second);
        await Assert.That(await ReadAsync(staging, second)).IsEquivalentTo([(byte)1, (byte)2, (byte)3], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((await ReadAsync(staging, first))?.Length).IsEqualTo(Zip.Length);
        await Assert.That(await staging.OpenAsync(ImportIds.New(), CancellationToken.None)).IsNull();
        await Assert.That(await staging.OpenAsync("../not-an-id", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task Uploads_a_day_old_go_at_the_next_upload()
    {
        // An admin who uploads a backup and never applies it leaves it behind: it doesn't stay.
        // The app's clock a month behind Blob Storage's: an upload's age counts by the app's clock,
        // as the day it's compared with does (F-0293).
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromDays(-30));
        var staging = await CreateAsync(clock);
        using var old = new MemoryStream(Zip);
        using var recent = new MemoryStream(Zip);
        using var next = new MemoryStream(Zip);
        var oldId = await staging.SaveAsync(old, CancellationToken.None);
        var recentId = await staging.SaveAsync(recent, CancellationToken.None);
        var keptWhileRecent = await ReadAsync(staging, oldId);
        clock.Advance(TimeSpan.FromHours(25));

        // Until the next upload, an old one is still there to apply.
        var keptUntilNext = await ReadAsync(staging, oldId);
        var nextId = await staging.SaveAsync(next, CancellationToken.None);

        await Assert.That(keptWhileRecent).IsNotNull();
        await Assert.That(keptUntilNext).IsNotNull();
        await Assert.That(await staging.OpenAsync(oldId, CancellationToken.None)).IsNull();
        await Assert.That(await staging.OpenAsync(recentId, CancellationToken.None)).IsNull();
        await Assert.That(await ReadAsync(staging, nextId)).IsNotNull();
    }

    [Test]
    public async Task The_reset_deletes_every_upload_waiting_and_counts_them()
    {
        var staging = await CreateAsync(new TestClock());
        var empty = await staging.ClearAsync(CancellationToken.None);
        using var one = new MemoryStream(Zip);
        using var two = new MemoryStream(Zip);
        var first = await staging.SaveAsync(one, CancellationToken.None);
        await staging.SaveAsync(two, CancellationToken.None);

        var cleared = await staging.ClearAsync(CancellationToken.None);

        await Assert.That(empty).IsEqualTo(0);
        await Assert.That(cleared).IsEqualTo(2);
        await Assert.That(await staging.OpenAsync(first, CancellationToken.None)).IsNull();
        await Assert.That(await staging.ClearAsync(CancellationToken.None)).IsEqualTo(0);
    }

    private static async Task<byte[]?> ReadAsync(IImportStaging staging, string id)
    {
        await using var stream = await staging.OpenAsync(id, CancellationToken.None);
        if (stream is null)
        {
            return null;
        }

        // The review reads the zip's entries, which seeks.
        stream.Seek(0, SeekOrigin.End);
        stream.Seek(0, SeekOrigin.Begin);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        return copy.ToArray();
    }
}

/// <summary>The import staging's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryImportStagingTests : ImportStagingContract
{
    /// <inheritdoc />
    protected override Task<IImportStaging> CreateAsync(TimeProvider clock) => Task.FromResult<IImportStaging>(new MemoryImportStaging(clock));
}

/// <summary>The import staging's cases against Blob Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(BlobImportStagingTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class BlobImportStagingTests(ContractStorage storage) : ImportStagingContract
{
    /// <inheritdoc />
    protected override async Task<IImportStaging> CreateAsync(TimeProvider clock)
    {
        await storage.EmptyAsync();
        return new BlobImportStaging(storage.Blobs, clock);
    }
}
