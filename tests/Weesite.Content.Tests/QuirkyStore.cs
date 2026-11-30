using System.Collections.Concurrent;
using Weesite.Content.Sources;

namespace Weesite.Content.Tests;

/// <summary>
/// A content store around the file store, for what it can't do: it lists every write of a file as
/// a version (the file store keeps none), and it can fail a file's next write or its deletes, as a
/// busy or broken Blob Storage would.
/// </summary>
internal sealed class QuirkyStore(IContentStore inner) : IContentStore
{
    private readonly ConcurrentDictionary<string, List<(Revision Revision, string Text)>> _versions = new(StringComparer.Ordinal);

    /// <summary>Gets the paths whose next write answers "changed meanwhile" without writing, once each.</summary>
    public ConcurrentDictionary<string, bool> FailNextWrite { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the paths whose every write answers "changed meanwhile" without writing.</summary>
    public ConcurrentDictionary<string, bool> FailWrites { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the paths whose deletes throw, as a store that can't be reached.</summary>
    public ConcurrentDictionary<string, bool> ThrowOnDelete { get; } = new(StringComparer.Ordinal);

    public Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken) => inner.ReadAsync(path, cancellationToken);

    public Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) =>
        WriteAsync(path, text, ifMatch, null, cancellationToken);

    public async Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken)
    {
        if (FailNextWrite.TryRemove(path, out _) || FailWrites.ContainsKey(path))
        {
            return null;
        }

        var etag = await inner.WriteAsync(path, text, ifMatch, basedOn, cancellationToken);
        if (etag is not null)
        {
            var versions = _versions.GetOrAdd(path, _ => []);
            lock (versions)
            {
                versions.Add((new Revision($"v{versions.Count + 1}", DateTimeOffset.UtcNow, false), text));
            }
        }

        return etag;
    }

    public Task<string?> BumpVersionAsync(CancellationToken cancellationToken) => inner.BumpVersionAsync(cancellationToken);

    public Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken)
    {
        if (!_versions.TryGetValue(path, out var versions))
        {
            return Task.FromResult<IReadOnlyList<Revision>>([]);
        }

        lock (versions)
        {
            return Task.FromResult<IReadOnlyList<Revision>>([.. versions.Select((v, i) => v.Revision with { IsCurrent = i == versions.Count - 1 }).Reverse()]);
        }
    }

    public Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken)
    {
        if (!_versions.TryGetValue(path, out var versions))
        {
            return Task.FromResult<string?>(null);
        }

        lock (versions)
        {
            return Task.FromResult<string?>(versions.FirstOrDefault(v => v.Revision.VersionId == versionId).Text);
        }
    }

    public async Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken)
    {
        if (ThrowOnDelete.ContainsKey(path))
        {
            throw new IOException($"The store couldn't delete {path}.");
        }

        if (!await inner.DeleteAsync(path, ifMatch, cancellationToken))
        {
            return false;
        }

        // A new life starts without the versions of the last (T-0122).
        _versions.TryRemove(path, out _);
        return true;
    }

    public Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken) => inner.ReadSettingsFileAsync(name, cancellationToken);

    public Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken) =>
        inner.WriteSettingsFileAsync(name, text, ifMatch, cancellationToken);
}
