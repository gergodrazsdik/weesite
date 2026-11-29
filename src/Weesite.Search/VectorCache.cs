namespace Weesite.Search;

/// <summary>
/// The chunk vectors <see cref="SearchIndexProvider"/> keeps for its builds: what the vector store
/// holds (as last loaded or saved), by item, and every known vector by passage hash. Not
/// thread-safe: the provider uses it under its lock.
/// </summary>
internal sealed class VectorCache
{
    // What the store holds (as last loaded or saved), by item.
    private Dictionary<string, IReadOnlyDictionary<string, float[]>> _stored = [with(StringComparer.Ordinal)];

    /// <summary>
    /// Gets every known vector by passage hash. A change replaces the dictionary rather than
    /// changing it, so a build can read one outside the lock.
    /// </summary>
    public Dictionary<string, float[]> Known { get; private set; } = [with(StringComparer.Ordinal)];

    /// <summary>Gets how many vectors are known.</summary>
    public int Count => Known.Count;

    /// <summary>Replaces what the store holds with the vectors just read from it.</summary>
    /// <param name="items">The stored vectors, by item, then by passage hash.</param>
    public void Load(IReadOnlyDictionary<string, IReadOnlyDictionary<string, float[]>> items)
    {
        _stored = new Dictionary<string, IReadOnlyDictionary<string, float[]>>(items, StringComparer.Ordinal);
        Known = KnownOf(_stored);
    }

    /// <summary>
    /// Keeps a build's vectors for later builds. Items no longer in the catalog stay stored: a
    /// replica that hasn't reloaded yet mustn't delete what another just saved; the re-index job
    /// removes them.
    /// </summary>
    /// <param name="items">The build's vectors, by item.</param>
    /// <returns>The items whose chunks changed, to save; empty when none did.</returns>
    public List<KeyValuePair<string, IReadOnlyDictionary<string, float[]>>> Remember(IReadOnlyDictionary<string, IReadOnlyDictionary<string, float[]>> items)
    {
        var changed = items.Where(i => !_stored.TryGetValue(i.Key, out var old) || !SameChunks(old, i.Value)).ToList();
        if (changed.Count == 0)
        {
            return changed;
        }

        foreach (var (key, vectors) in changed)
        {
            _stored[key] = vectors;
        }

        Known = KnownOf(_stored);
        return changed;
    }

    // Every vector of the stored items, by passage hash. Rebuilt from them on each change, so a
    // passage that was edited away doesn't keep its vector until a restart (F-0064).
    private static Dictionary<string, float[]> KnownOf(Dictionary<string, IReadOnlyDictionary<string, float[]>> stored)
    {
        var known = new Dictionary<string, float[]>(StringComparer.Ordinal);
        foreach (var vector in stored.Values.SelectMany(i => i))
        {
            known[vector.Key] = vector.Value;
        }

        return known;
    }

    private static bool SameChunks(IReadOnlyDictionary<string, float[]> a, IReadOnlyDictionary<string, float[]> b) =>
        a.Count == b.Count && a.Keys.All(b.ContainsKey);
}
