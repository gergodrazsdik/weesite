using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Weesite.Content.Sources;

/// <summary>A content file with its ETag, as the editor opens it.</summary>
/// <param name="Path">The path in the content container, such as <c>posts/hello-world.md</c>.</param>
/// <param name="Text">The Markdown with its front matter.</param>
/// <param name="ETag">The version this text is, for conflict checks on save.</param>
/// <param name="BasedOn">
/// For an item's pending copy (ADR 0013), what its public copy was when the changes were started,
/// as <see cref="IContentStore.WriteAsync(string, string, string?, string?, CancellationToken)"/>
/// was given it; null for other files, and where the store doesn't keep it.
/// </param>
public sealed record StoredFile(string Path, string Text, string ETag, string? BasedOn = null)
{
    /// <summary>Gets when the file was last written, where the store says (F-0342).</summary>
    public DateTimeOffset? SavedAt { get; init; }
}

/// <summary>An earlier version of a content file (Blob versioning).</summary>
/// <param name="VersionId">The version's ID.</param>
/// <param name="SavedAt">When it was written.</param>
/// <param name="IsCurrent">Whether it's the current version.</param>
public sealed record Revision(string VersionId, DateTimeOffset SavedAt, bool IsCurrent);

/// <summary>
/// Writes content files for the editor (ADR 0005): conditional writes for ETag conflict checks,
/// the version marker other replicas watch, and revisions.
/// </summary>
public interface IContentStore
{
    /// <summary>Reads a content file.</summary>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The file, or null when there's none.</returns>
    Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Writes a content file if it's still the version the editor opened: <paramref name="ifMatch"/>
    /// is that version's ETag, or null to create a file that mustn't exist yet.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="text">The new text.</param>
    /// <param name="ifMatch">The expected ETag, or null for a new file.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The new ETag, or null when the file changed (or exists) meanwhile.</returns>
    Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) =>
        WriteAsync(path, text, ifMatch, null, cancellationToken);

    /// <summary>
    /// Writes a content file as <see cref="WriteAsync(string, string, string?, CancellationToken)"/>
    /// does, and keeps what it's based on with it: for an item's pending copy, what its public copy
    /// was when the changes were started (ADR 0013), which <see cref="ReadAsync"/> gives back.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="text">The new text.</param>
    /// <param name="ifMatch">The expected ETag, or null for a new file.</param>
    /// <param name="basedOn">What it's based on, or null for nothing.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The new ETag, or null when the file changed (or exists) meanwhile.</returns>
    Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken);

    /// <summary>Changes the version marker, so other replicas reload.</summary>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The new version, as the source reports it.</returns>
    Task<string?> BumpVersionAsync(CancellationToken cancellationToken);

    /// <summary>Lists a file's versions, newest first.</summary>
    /// <param name="path">The path.</param>
    /// <param name="cancellationToken">Stops the listing.</param>
    /// <returns>The versions; empty where the store keeps none.</returns>
    Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a content file (T-0110). Its earlier versions stay in storage for the retention
    /// period but are no longer listed: <see cref="ListRevisionsAsync"/> shows only the versions of
    /// a file's current life, so a new file at the same path starts without them.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="ifMatch">The ETag it was read at: someone else's newer save isn't deleted.</param>
    /// <param name="cancellationToken">Stops the delete.</param>
    /// <returns>True when it was deleted; false when it's gone already or has changed.</returns>
    Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken);

    /// <summary>Reads an earlier version of a file.</summary>
    /// <param name="path">The path.</param>
    /// <param name="versionId">The version.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The text, or null.</returns>
    Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken);

    /// <summary>Reads a file of the settings container, such as <c>authors.json</c>.</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The file, or null when there's none.</returns>
    Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken);

    /// <summary>Writes a file of the settings container if it's still the version that was read (as <see cref="WriteAsync(string, string, string?, CancellationToken)"/>).</summary>
    /// <param name="name">The file's name.</param>
    /// <param name="text">The new text.</param>
    /// <param name="ifMatch">The expected ETag, or null for a new file.</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The new ETag, or null when the file changed (or exists) meanwhile.</returns>
    Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken);
}

/// <summary>
/// How long earlier versions of posts, pages and settings files stay (F-0240): a file keeps its
/// newest <see cref="Keep"/> earlier versions, and older ones until <see cref="Days"/> days after
/// they were replaced. The app applies it on each save and delete, because a storage lifecycle
/// rule can only count from when a version was written, which for a long-unchanged file is
/// already past the limit when it's replaced.
/// </summary>
/// <param name="Keep">The earlier versions every file keeps, however old (<c>Content:VersionsKept</c>, 50).</param>
/// <param name="Days">How long an earlier version beyond those stays after it was replaced (<c>Content:VersionDays</c>, 90).</param>
public sealed record VersionRetention(int Keep, int Days)
{
    /// <summary>Gets the defaults: 50 versions, 90 days.</summary>
    public static VersionRetention Default { get; } = new(50, 90);

    /// <summary>Reads <c>Content:VersionsKept</c> and <c>Content:VersionDays</c>.</summary>
    /// <param name="configuration">The app's configuration.</param>
    /// <returns>The retention; negative values count as 0.</returns>
    public static VersionRetention From(IConfiguration configuration) => new(
        Math.Max(0, configuration.GetValue("Content:VersionsKept", Default.Keep)),
        Math.Max(0, configuration.GetValue("Content:VersionDays", Default.Days)));

    /// <summary>
    /// Picks the versions to delete: those beyond the newest <see cref="Keep"/> earlier versions
    /// that were replaced more than <see cref="Days"/> days before <paramref name="now"/>. A
    /// version was replaced when the next one was written; the newest version of a deleted file
    /// has no next one and stays.
    /// </summary>
    /// <param name="versions">Every version of one file, in any order.</param>
    /// <param name="now">The time now.</param>
    /// <returns>The IDs of the versions to delete.</returns>
    public IReadOnlyList<string> Expired(IEnumerable<(string VersionId, DateTimeOffset WrittenAt, bool IsCurrent)> versions, DateTimeOffset now)
    {
        var cutoff = now.AddDays(-Days);
        var expired = new List<string>();
        var earlier = 0;
        DateTimeOffset? replacedAt = null;
        // Newest first; the current version is the newest, and version IDs (timestamps to 100 ns)
        // order versions written within the same second.
        foreach (var (versionId, writtenAt, isCurrent) in versions
            .OrderByDescending(v => v.IsCurrent)
            .ThenByDescending(v => v.WrittenAt)
            .ThenByDescending(v => v.VersionId, StringComparer.Ordinal))
        {
            if (!isCurrent)
            {
                earlier++;
                if (earlier > Keep && replacedAt is { } replaced && replaced < cutoff)
                {
                    expired.Add(versionId);
                }
            }

            replacedAt = writtenAt;
        }

        return expired;
    }
}

/// <summary>
/// Content files in Blob Storage, with Blob versioning for revisions (infra/app turns it on). Each
/// save and delete removes the file's versions that <see cref="VersionRetention"/> lets go.
/// </summary>
/// <param name="blobs">The storage account.</param>
/// <param name="retention">How long earlier versions stay.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">Logs versions it couldn't delete.</param>
public sealed partial class BlobContentStore(BlobServiceClient blobs, VersionRetention retention, TimeProvider time, ILogger<BlobContentStore> logger) : IContentStore, IContentSource
{
    /// <summary>Initializes a new instance of the <see cref="BlobContentStore"/> class with the default retention.</summary>
    /// <param name="blobs">The storage account.</param>
    public BlobContentStore(BlobServiceClient blobs)
        : this(blobs, VersionRetention.Default, TimeProvider.System, NullLogger<BlobContentStore>.Instance)
    {
    }

    private BlobContainerClient Content => blobs.GetBlobContainerClient(ContentContainers.Content);

    private BlobContainerClient Settings => blobs.GetBlobContainerClient(ContentContainers.Settings);

    // As a content source (T-0208): the same containers, so one class reads and writes them, and
    // owns the version marker it bumps.

    /// <inheritdoc />
    public async Task<IReadOnlyList<SourceFile>> ReadContentAsync(CancellationToken cancellationToken)
    {
        if (!await Content.ExistsAsync(cancellationToken))
        {
            return [];
        }

        // Items and their pending copies only (T-0201): another .md in the container isn't an
        // item, and would load as one.
        var names = new List<string>();
        await foreach (var blob in Content.GetBlobsAsync(cancellationToken: cancellationToken))
        {
            if (ContentPaths.IsValid(blob.Name) || ContentPaths.IsPending(blob.Name))
            {
                names.Add(blob.Name);
            }
        }

        // Eight at a time; a file deleted between the listing and its download (on another
        // replica) is skipped, not the whole load (F-0108).
        var files = new System.Collections.Concurrent.ConcurrentBag<SourceFile>();
        await Parallel.ForEachAsync(names, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken }, async (name, token) =>
        {
            if (await ReadAsync(Content, name, token) is { } file)
            {
                files.Add(new SourceFile(name, file.Text) { SavedAt = file.SavedAt });
            }
        });
        return [.. files.OrderBy(f => f.Path, StringComparer.Ordinal)];
    }

    /// <inheritdoc />
    public async Task<string?> ReadSettingsAsync(CancellationToken cancellationToken) =>
        (await ReadSettingsFileAsync(ContentContainers.SiteSettingsFile, cancellationToken))?.Text;

    /// <inheritdoc />
    async Task<string?> IContentSource.ReadSettingsFileAsync(string name, CancellationToken cancellationToken) =>
        (await ReadSettingsFileAsync(name, cancellationToken))?.Text;

    /// <inheritdoc />
    public async Task<string?> ReadVersionAsync(CancellationToken cancellationToken)
    {
        try
        {
            return (await Settings.GetBlobClient(ContentContainers.VersionFile).GetPropertiesAsync(cancellationToken: cancellationToken)).Value.ETag.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken) => ReadAsync(Content, path, cancellationToken);

    /// <summary>The metadata that ties a content file's versions to one life of the file (F-0054).</summary>
    internal const string LifeKey = "life";

    /// <summary>The metadata that holds what a pending copy is based on (ADR 0013).</summary>
    internal const string BasedOnKey = "basedon";

    /// <inheritdoc />
    public Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) =>
        WriteAsync(path, text, ifMatch, null, cancellationToken);

    /// <inheritdoc />
    public async Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken)
    {
        // A new file starts a life with its own ID; every later save carries it on, so the
        // versions of one life share it, and a file deleted and written again starts a new one
        // (F-0054). Files from before this have none, on every version, which matches too.
        string? life;
        if (ifMatch is null)
        {
            life = Guid.NewGuid().ToString("N");
        }
        else
        {
            try
            {
                var properties = await Content.GetBlobClient(path).GetPropertiesAsync(new BlobRequestConditions { IfMatch = new ETag(ifMatch) }, cancellationToken);
                life = properties.Value.Metadata.TryGetValue(LifeKey, out var value) ? value : null;
            }
            catch (RequestFailedException ex) when (ex.Status is 404 or 412)
            {
                return null;
            }
        }

        var metadata = new Dictionary<string, string>();
        if (life is not null)
        {
            metadata[LifeKey] = life;
        }

        if (basedOn is not null)
        {
            metadata[BasedOnKey] = basedOn;
        }

        var etag = await WriteAsync(Content, path, text, "text/markdown; charset=utf-8", ifMatch, cancellationToken, metadata.Count > 0 ? metadata : null);
        if (etag is not null)
        {
            await PruneVersionsAsync(Content, path, retention, cancellationToken);
        }

        return etag;
    }

    /// <inheritdoc />
    public Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken) => ReadAsync(Settings, name, cancellationToken);

    /// <inheritdoc />
    public async Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken)
    {
        var etag = await WriteAsync(Settings, name, text, "application/json; charset=utf-8", ifMatch, cancellationToken);
        if (etag is not null)
        {
            await PruneVersionsAsync(Settings, name, retention, cancellationToken);
        }

        return etag;
    }

    /// <summary>
    /// Deletes the file's versions that the retention lets go (F-0240). Never fails the save it
    /// follows: a version it can't delete now (no permission yet, a concurrent save deleted it)
    /// goes at a later save.
    /// </summary>
    /// <param name="container">The file's container.</param>
    /// <param name="path">The file's path.</param>
    /// <param name="keep">Which versions stay.</param>
    /// <param name="cancellationToken">Stops the clean-up.</param>
    /// <returns>A task that completes when the clean-up has finished.</returns>
    private async Task PruneVersionsAsync(BlobContainerClient container, string path, VersionRetention keep, CancellationToken cancellationToken)
    {
        try
        {
            var versions = new List<(string VersionId, DateTimeOffset WrittenAt, bool IsCurrent)>();
            await foreach (var item in container.GetBlobsAsync(BlobTraits.None, BlobStates.Version, path, cancellationToken))
            {
                if (item.Name == path && item.VersionId is { } id)
                {
                    versions.Add((id, item.Properties.LastModified ?? DateTimeOffset.MinValue, item.IsLatestVersion == true));
                }
            }

            var blob = container.GetBlobClient(path);
            foreach (var id in keep.Expired(versions, time.GetUtcNow()))
            {
                try
                {
                    await blob.WithVersion(id).DeleteAsync(cancellationToken: cancellationToken);
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // Another save deleted it first.
                }
            }
        }
        catch (RequestFailedException ex)
        {
            // No versioning (the local emulator) answers 400; no permission to delete versions
            // (infra/app not applied yet) 403.
            LogPruneFailed(ex, path, ex.Status);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete the old versions of {Path} (status {Status}); a later save tries again")]
    private partial void LogPruneFailed(Exception exception, string path, int status);

    private static async Task<StoredFile?> ReadAsync(BlobContainerClient container, string path, CancellationToken cancellationToken)
    {
        try
        {
            var download = await container.GetBlobClient(path).DownloadContentAsync(cancellationToken);
            var basedOn = download.Value.Details.Metadata is { } metadata && metadata.TryGetValue(BasedOnKey, out var value) ? value : null;
            return new StoredFile(path, download.Value.Content.ToString(), download.Value.Details.ETag.ToString(), basedOn) { SavedAt = download.Value.Details.LastModified };
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    private static async Task<string?> WriteAsync(BlobContainerClient container, string path, string text, string contentType, string? ifMatch, CancellationToken cancellationToken, IDictionary<string, string>? metadata = null)
    {
        var conditions = ifMatch is null ? new BlobRequestConditions { IfNoneMatch = ETag.All } : new BlobRequestConditions { IfMatch = new ETag(ifMatch) };
        try
        {
            await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
            var result = await container.GetBlobClient(path).UploadAsync(
                BinaryData.FromString(text),
                new BlobUploadOptions { Conditions = conditions, HttpHeaders = new BlobHttpHeaders { ContentType = contentType }, Metadata = metadata },
                cancellationToken);
            return result.Value.ETag.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<string?> BumpVersionAsync(CancellationToken cancellationToken)
    {
        var container = blobs.GetBlobContainerClient(ContentContainers.Settings);
        await container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);
        var result = await container.GetBlobClient(ContentContainers.VersionFile)
            .UploadAsync(BinaryData.FromString(Guid.NewGuid().ToString("N")), overwrite: true, cancellationToken);

        // The marker changes on every save; its earlier values are worth nothing.
        await PruneVersionsAsync(container, ContentContainers.VersionFile, new VersionRetention(0, 0), cancellationToken);
        return result.Value.ETag.ToString();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken)
    {
        var versions = new List<(Revision Revision, string? Life)>();
        try
        {
            await foreach (var item in Content.GetBlobsAsync(BlobTraits.Metadata, BlobStates.Version, path, cancellationToken))
            {
                if (item.Name == path && item.VersionId is { } id)
                {
                    var life = item.Metadata is { } metadata && metadata.TryGetValue(LifeKey, out var value) ? value : null;
                    versions.Add((new Revision(id, item.Properties.LastModified ?? DateTimeOffset.MinValue, item.IsLatestVersion == true), life));
                }
            }
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 404)
        {
            // No versioning (the local emulator) or no container: no revisions.
            return [];
        }

        return OfCurrentLife(versions);
    }

    /// <summary>
    /// Keeps the versions of the file's current life, newest first (T-0110, F-0054): those with
    /// the current version's life ID, so a file deleted and written again doesn't show the old
    /// one's versions. Each version has its own creation time, so that can't tell lives apart.
    /// </summary>
    /// <param name="versions">Every version with its life ID, if any.</param>
    /// <returns>The revisions to list.</returns>
    internal static IReadOnlyList<Revision> OfCurrentLife(IReadOnlyList<(Revision Revision, string? Life)> versions)
    {
        var current = versions.FirstOrDefault(v => v.Revision.IsCurrent);
        return [.. versions
            .Where(v => current.Revision is null || string.Equals(v.Life, current.Life, StringComparison.Ordinal))
            .Select(v => v.Revision)
            .OrderByDescending(r => r.SavedAt)];
    }

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken)
    {
        try
        {
            await Content.GetBlobClient(path).DeleteAsync(
                DeleteSnapshotsOption.IncludeSnapshots,
                new BlobRequestConditions { IfMatch = new ETag(ifMatch) },
                cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status is 404 or 412)
        {
            return false;
        }

        // Its last text stays as an earlier version, which the retention keeps like any other.
        await PruneVersionsAsync(Content, path, retention, cancellationToken);
        return true;
    }

    /// <inheritdoc />
    public async Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken)
    {
        try
        {
            var download = await Content.GetBlobClient(path).WithVersion(versionId).DownloadContentAsync(cancellationToken);
            return download.Value.Content.ToString();
        }
        catch (RequestFailedException ex) when (ex.Status is 400 or 404)
        {
            return null;
        }
    }
}

/// <summary>
/// Content files in a directory (tests, <c>Content:Path</c>): ETags are content hashes, no
/// revisions, and the version marker lives in memory (only one app reads a directory), as does what
/// a pending copy is based on (ADR 0013): after a restart that's unknown.
/// </summary>
public sealed class FileContentStore(string root) : IContentStore, IContentSource
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _basedOn = new(StringComparer.Ordinal);
    private int _version;

    // As a content source (T-0208): the same directory, so one class reads and writes it, and
    // owns the version marker it bumps: a save's reload sees the version it made.

    /// <inheritdoc />
    public async Task<IReadOnlyList<SourceFile>> ReadContentAsync(CancellationToken cancellationToken)
    {
        var content = Path.Combine(root, ContentContainers.Content);
        if (!Directory.Exists(content))
        {
            return [];
        }

        var files = new List<SourceFile>();
        foreach (var file in Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var path = Path.GetRelativePath(content, file).Replace('\\', '/');
            // Items and their pending copies only, .md in any case, as the blob store reads them (T-0201).
            if (!ContentPaths.IsValid(path) && !ContentPaths.IsPending(path))
            {
                continue;
            }

            files.Add(new SourceFile(path, await File.ReadAllTextAsync(file, cancellationToken)) { SavedAt = File.GetLastWriteTimeUtc(file) });
        }

        return files;
    }

    /// <inheritdoc />
    public async Task<string?> ReadSettingsAsync(CancellationToken cancellationToken) =>
        (await ReadSettingsFileAsync(ContentContainers.SiteSettingsFile, cancellationToken))?.Text;

    /// <inheritdoc />
    async Task<string?> IContentSource.ReadSettingsFileAsync(string name, CancellationToken cancellationToken) =>
        (await ReadSettingsFileAsync(name, cancellationToken))?.Text;

    /// <inheritdoc />
    public Task<string?> ReadVersionAsync(CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Volatile.Read(ref _version).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <inheritdoc />
    public async Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken) =>
        await ReadFileAsync(path, FullPath(path), cancellationToken) is { } file
            ? file with { BasedOn = _basedOn.TryGetValue(path, out var basedOn) && basedOn.StartsWith(file.ETag + " ", StringComparison.Ordinal) ? basedOn[(file.ETag.Length + 1)..] : null }
            : null;

    /// <inheritdoc />
    public Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) =>
        WriteAsync(path, text, ifMatch, null, cancellationToken);

    /// <inheritdoc />
    public async Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken)
    {
        var etag = await WriteFileAsync(FullPath(path), text, ifMatch, cancellationToken);
        if (etag is not null)
        {
            // Kept with the ETag it was written at: a file changed by hand since isn't based on it.
            if (basedOn is null)
            {
                _basedOn.TryRemove(path, out _);
            }
            else
            {
                _basedOn[path] = $"{etag} {basedOn}";
            }
        }

        return etag;
    }

    /// <inheritdoc />
    public Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        return ReadFileAsync(name, SettingsPath(name), cancellationToken);
    }

    /// <inheritdoc />
    public Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(name);
        return WriteFileAsync(SettingsPath(name), text, ifMatch, cancellationToken);
    }

    private static async Task<StoredFile?> ReadFileAsync(string path, string file, CancellationToken cancellationToken)
    {
        if (!File.Exists(file))
        {
            return null;
        }

        var text = await File.ReadAllTextAsync(file, cancellationToken);
        return new StoredFile(path, text, Hash(text));
    }

    private static async Task<string?> WriteFileAsync(string file, string text, string? ifMatch, CancellationToken cancellationToken)
    {
        var gate = Locks.GetOrAdd(file, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            var exists = File.Exists(file);
            if ((ifMatch is null && exists)
                || (ifMatch is not null && (!exists || Hash(await File.ReadAllTextAsync(file, cancellationToken)) != ifMatch)))
            {
                return null;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await AtomicFile.WriteAllTextAsync(file, text, cancellationToken);
            return Hash(text);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public Task<string?> BumpVersionAsync(CancellationToken cancellationToken) =>
        Task.FromResult<string?>(Interlocked.Increment(ref _version).ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <inheritdoc />
    public Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<Revision>>([]);

    /// <inheritdoc />
    public async Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken)
    {
        var file = FullPath(path);
        var gate = Locks.GetOrAdd(file, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(file) || Hash(await File.ReadAllTextAsync(file, cancellationToken)) != ifMatch)
            {
                return false;
            }

            File.Delete(file);
            _basedOn.TryRemove(path, out _);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <inheritdoc />
    public Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken) =>
        Task.FromResult<string?>(null);

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];

    // Settings files are plain names such as "authors.json".
    private string SettingsPath(string name) =>
        name.Length > 0 && name == Path.GetFileName(name)
            ? Path.Combine(root, ContentContainers.Settings, name)
            : throw new ArgumentException($"'{name}' isn't a settings file name.", nameof(name));

    // Paths are "posts/x.md" or "pages/x.md" as the editor makes them; nothing may leave the root.
    private string FullPath(string path)
    {
        var content = Path.GetFullPath(Path.Combine(root, ContentContainers.Content));
        var full = Path.GetFullPath(Path.Combine(content, path));
        return full.StartsWith(content + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full
            : throw new ArgumentException($"'{path}' isn't a content path.", nameof(path));
    }
}
