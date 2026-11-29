using System.Globalization;
using Azure.Storage.Blobs.Models;

namespace Weesite.Web;

/// <summary>
/// When a staged blob was written, by the app's clock (F-0293). The stagings delete old blobs by
/// comparing times from the app's <see cref="TimeProvider"/>; Blob Storage's LastModified is its own
/// clock's, which a test's clock doesn't move. So the app writes its time in the blob's metadata.
/// </summary>
internal static class StagedBlobs
{
    /// <summary>The app's time now, as written in a blob's metadata.</summary>
    /// <param name="time">The app's clock.</param>
    /// <returns>The time, round-trip format.</returns>
    public static string Stamp(TimeProvider time) => time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture);

    /// <summary>When the app wrote a blob: its metadata's time, or LastModified for one written before.</summary>
    /// <param name="blob">The blob, listed with its metadata.</param>
    /// <param name="key">The metadata key.</param>
    /// <returns>The time.</returns>
    public static DateTimeOffset? WrittenAt(BlobItem blob, string key) =>
        blob.Metadata is { } metadata && metadata.TryGetValue(key, out var written)
            && DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)
            ? at
            : blob.Properties.LastModified;
}
