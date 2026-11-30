using System.Collections.Concurrent;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Weesite.Web.Agents;

/// <summary>A staged upload: its bytes, or that its retry has used them.</summary>
/// <param name="Data">The bytes; empty once used.</param>
/// <param name="Used">Whether a retry stored them already.</param>
internal sealed record StagedUpload(byte[] Data, bool Used);

/// <summary>
/// Where the files extension's bytes wait between the transfer and the retry (T-0202): every
/// replica reads the same, so the retry may reach another replica than the transfer.
/// </summary>
internal interface IUploadStaging
{
    /// <summary>
    /// Claims a target before its bytes are read (F-0319): of the transfers sent to one target, on
    /// any replica, only the one that claims it reads its body, so parallel ones can't each hold a
    /// file in memory. A claimed target reads as nothing arrived until its write.
    /// </summary>
    /// <param name="targetId">The target's ID.</param>
    /// <param name="cancellationToken">Cancels the claim.</param>
    /// <returns>The claim, for the write or the release; null when the target was claimed or written already.</returns>
    Task<string?> TryClaimAsync(string targetId, CancellationToken cancellationToken);

    /// <summary>Stores the bytes of a target this transfer claimed.</summary>
    /// <param name="targetId">The target's ID.</param>
    /// <param name="claim">The claim <see cref="TryClaimAsync"/> gave.</param>
    /// <param name="data">The bytes.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>False when the claim is gone (swept, or not this one's): a target takes one write.</returns>
    Task<bool> TryWriteAsync(string targetId, string claim, byte[] data, CancellationToken cancellationToken);

    /// <summary>Gives a claimed target back, unwritten, when its transfer failed, so it can be sent again.</summary>
    /// <param name="targetId">The target's ID.</param>
    /// <param name="claim">The claim <see cref="TryClaimAsync"/> gave.</param>
    /// <param name="cancellationToken">Cancels the release.</param>
    /// <returns>A task.</returns>
    Task ReleaseAsync(string targetId, string claim, CancellationToken cancellationToken);

    /// <summary>Reads a target's bytes.</summary>
    /// <param name="targetId">The target's ID.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The staged upload, or null when nothing arrived, or it's still arriving.</returns>
    Task<StagedUpload?> ReadAsync(string targetId, CancellationToken cancellationToken);

    /// <summary>Drops a target's bytes once a retry stored them, keeping that it was used.</summary>
    /// <param name="targetId">The target's ID.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task.</returns>
    Task MarkUsedAsync(string targetId, CancellationToken cancellationToken);

    /// <summary>Deletes what was staged before a time: no request state can use it any more.</summary>
    /// <param name="before">The time.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>A task.</returns>
    Task SweepAsync(DateTimeOffset before, CancellationToken cancellationToken);
}

/// <summary>Target IDs: 32 random bytes in base64url, so they can't name anything else.</summary>
internal static class UploadTargetIds
{
    /// <summary>Whether a string is a target ID this app made.</summary>
    /// <param name="id">The string.</param>
    /// <returns>True when it is.</returns>
    public static bool IsValid(string? id) => id is { Length: 43 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>
/// Staged uploads in the private <c>uploads</c> Blob container, which the app creates: one blob per
/// target, claimed empty only if it doesn't exist, written at the claim's ETag, emptied and marked
/// once used, and deleted by the sweep.
/// </summary>
internal sealed class BlobUploadStaging(BlobServiceClient blobs, TimeProvider time) : IUploadStaging
{
    /// <summary>The container's name.</summary>
    public const string ContainerName = "uploads";

    private const string UsedKey = "used";

    // A target claimed by a transfer whose bytes are still on their way (F-0319).
    private const string ClaimedKey = "claimed";

    // When the app wrote a blob, by its own clock (F-0293): the sweep's times are the app's, and Blob
    // Storage's LastModified is its own clock's. Blobs from before have only LastModified.
    private const string WrittenKey = "written";

    private int _created;

    private BlobContainerClient Container => blobs.GetBlobContainerClient(ContainerName);

    /// <inheritdoc />
    public async Task<string?> TryClaimAsync(string targetId, CancellationToken cancellationToken)
    {
        if (!UploadTargetIds.IsValid(targetId))
        {
            return null;
        }

        await CreateAsync(cancellationToken);
        try
        {
            // If-None-Match: * makes the claim once, whichever replica takes it.
            var claimed = await Container.GetBlobClient(targetId).UploadAsync(
                BinaryData.Empty,
                new BlobUploadOptions
                {
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All },
                    Metadata = new Dictionary<string, string>(Written()) { [ClaimedKey] = "true" },
                },
                cancellationToken);
            return claimed.Value.ETag.ToString();
        }
        catch (RequestFailedException e) when (e.Status is StatusCodes.Status409Conflict or StatusCodes.Status412PreconditionFailed)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> TryWriteAsync(string targetId, string claim, byte[] data, CancellationToken cancellationToken)
    {
        if (!UploadTargetIds.IsValid(targetId))
        {
            return false;
        }

        try
        {
            // At the claim's ETag: only the transfer that claimed the target writes it, once.
            await Container.GetBlobClient(targetId).UploadAsync(
                BinaryData.FromBytes(data),
                new BlobUploadOptions { Conditions = new BlobRequestConditions { IfMatch = new ETag(claim) }, Metadata = Written() },
                cancellationToken);
            return true;
        }
        catch (RequestFailedException e) when (e.Status is StatusCodes.Status404NotFound or StatusCodes.Status409Conflict or StatusCodes.Status412PreconditionFailed)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task ReleaseAsync(string targetId, string claim, CancellationToken cancellationToken)
    {
        if (!UploadTargetIds.IsValid(targetId))
        {
            return;
        }

        try
        {
            await Container.GetBlobClient(targetId).DeleteIfExistsAsync(conditions: new BlobRequestConditions { IfMatch = new ETag(claim) }, cancellationToken: cancellationToken);
        }
        catch (RequestFailedException e) when (e.Status == StatusCodes.Status412PreconditionFailed)
        {
            // Written or claimed again meanwhile: not this transfer's to give back.
        }
    }

    /// <inheritdoc />
    public async Task<StagedUpload?> ReadAsync(string targetId, CancellationToken cancellationToken)
    {
        if (!UploadTargetIds.IsValid(targetId))
        {
            return null;
        }

        try
        {
            var download = (await Container.GetBlobClient(targetId).DownloadContentAsync(cancellationToken)).Value;
            return download.Details.Metadata.ContainsKey(ClaimedKey)
                ? null
                : new StagedUpload(download.Content.ToArray(), download.Details.Metadata.ContainsKey(UsedKey));
        }
        catch (RequestFailedException e) when (e.Status == StatusCodes.Status404NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task MarkUsedAsync(string targetId, CancellationToken cancellationToken)
    {
        if (UploadTargetIds.IsValid(targetId))
        {
            await Container.GetBlobClient(targetId).UploadAsync(
                BinaryData.Empty,
                new BlobUploadOptions { Metadata = new Dictionary<string, string>(Written()) { [UsedKey] = "true" } },
                cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task SweepAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        if (!await Container.ExistsAsync(cancellationToken))
        {
            return;
        }

        await foreach (var blob in Container.GetBlobsAsync(BlobTraits.Metadata, BlobStates.None, prefix: null, cancellationToken))
        {
            if (StagedBlobs.WrittenAt(blob, WrittenKey) < before)
            {
                await Container.DeleteBlobIfExistsAsync(blob.Name, cancellationToken: cancellationToken);
            }
        }
    }

    private Dictionary<string, string> Written() => new() { [WrittenKey] = StagedBlobs.Stamp(time) };

    private async Task CreateAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _created) == 0)
        {
            await Container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
            Volatile.Write(ref _created, 1);
        }
    }
}

/// <summary>Staged uploads in memory: content from files (tests and local runs without storage).</summary>
internal sealed class MemoryUploadStaging(TimeProvider time) : IUploadStaging
{
    private readonly ConcurrentDictionary<string, Entry> _uploads = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public Task<string?> TryClaimAsync(string targetId, CancellationToken cancellationToken)
    {
        var claim = Guid.NewGuid().ToString("N");
        return Task.FromResult(UploadTargetIds.IsValid(targetId) && _uploads.TryAdd(targetId, new Entry(null, claim, time.GetUtcNow())) ? claim : null);
    }

    /// <inheritdoc />
    public Task<bool> TryWriteAsync(string targetId, string claim, byte[] data, CancellationToken cancellationToken) =>
        Task.FromResult(
            _uploads.TryGetValue(targetId, out var entry) && entry.Claim == claim
            && _uploads.TryUpdate(targetId, new Entry(new StagedUpload(data, false), null, time.GetUtcNow()), entry));

    /// <inheritdoc />
    public Task ReleaseAsync(string targetId, string claim, CancellationToken cancellationToken)
    {
        if (_uploads.TryGetValue(targetId, out var entry) && entry.Claim == claim)
        {
            _uploads.TryRemove(new KeyValuePair<string, Entry>(targetId, entry));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<StagedUpload?> ReadAsync(string targetId, CancellationToken cancellationToken) =>
        Task.FromResult(_uploads.TryGetValue(targetId, out var entry) ? entry.Upload : null);

    /// <inheritdoc />
    public Task MarkUsedAsync(string targetId, CancellationToken cancellationToken)
    {
        _uploads[targetId] = new Entry(new StagedUpload([], true), null, time.GetUtcNow());
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task SweepAsync(DateTimeOffset before, CancellationToken cancellationToken)
    {
        foreach (var (id, entry) in _uploads)
        {
            if (entry.At < before)
            {
                _uploads.TryRemove(id, out _);
            }
        }

        return Task.CompletedTask;
    }

    // A target: its bytes once written, or the claim of the transfer still sending them.
    private sealed record Entry(StagedUpload? Upload, string? Claim, DateTimeOffset At);
}
