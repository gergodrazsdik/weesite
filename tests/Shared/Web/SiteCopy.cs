namespace Weesite.Tests;

/// <summary>
/// A copy of the sample site in a temporary folder, so tests can save into it; deleted when
/// disposed. Linked into both web test projects (T-0216).
/// </summary>
internal sealed class SiteCopy : IDisposable
{
    /// <summary>Copies the content and settings: what tests that save need, without the media's 17 MB.</summary>
    public SiteCopy()
        : this("weesite-site-", ["content", "settings"])
    {
    }

    private SiteCopy(string prefix, string[]? folders)
    {
        Root = Directory.CreateTempSubdirectory(prefix).FullName;
        var seed = RepoPaths.Seed;
        foreach (var folder in folders ?? [""])
        {
            var source = Path.Combine(seed, folder);
            foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(Root, Path.GetRelativePath(seed, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }
        }
    }

    /// <summary>Gets the copy's folder.</summary>
    public string Root { get; }

    /// <summary>Copies the whole sample site, media included, as the browser tests serve it.</summary>
    /// <returns>The copy.</returns>
    public static SiteCopy Whole() => new("weesite-e2e-", null);

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(Root))
        {
            Directory.Delete(Root, recursive: true);
        }
    }
}
