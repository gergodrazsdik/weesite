namespace Weesite.Content;

/// <summary>
/// What a post's or page's path may look like: <c>posts/</c> or <c>pages/</c>, at most four
/// folders, a <c>.md</c> file (any case, as the site loads them). The editor checks every path it's
/// given, so a request can't reach another kind of file through it (T-0122). A public item's pending
/// changes are kept at <c>pending/</c> and its path (ADR 0013).
/// </summary>
public static class ContentPaths
{
    /// <summary>The folder a public item's pending changes are kept in, beside it (ADR 0013).</summary>
    public const string PendingFolder = "pending/";

    /// <summary>Gets whether a path is a content file's.</summary>
    /// <param name="path">The path, such as <c>posts/hello-world.md</c>.</param>
    /// <returns>True when it is one.</returns>
    public static bool IsValid(string? path) =>
        path is { Length: > 0 and <= 400 } p
        && !p.Contains('\\', StringComparison.Ordinal)
        && !p.Any(char.IsControl)
        && p.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
        && p.Split('/') is { Length: >= 2 and <= 6 } parts
        && parts[0] is "posts" or "pages"
        && parts.All(part => part.Length > 0 && part is not ("." or ".."));

    /// <summary>Gets the path of an item's pending copy (ADR 0013), such as <c>pending/posts/x.md</c>.</summary>
    /// <param name="path">The item's path.</param>
    /// <returns>The pending copy's path.</returns>
    public static string PendingOf(string path) => PendingFolder + path;

    /// <summary>Gets whether a path is an item's pending copy: <c>pending/</c> and a valid item path.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True when it is one.</returns>
    public static bool IsPending(string? path) =>
        path is not null && path.StartsWith(PendingFolder, StringComparison.Ordinal) && IsValid(path[PendingFolder.Length..]);

    /// <summary>Gets the item a pending copy belongs to.</summary>
    /// <param name="pendingPath">The pending copy's path, such as <c>pending/posts/x.md</c>.</param>
    /// <returns>The item's path, such as <c>posts/x.md</c>.</returns>
    public static string ItemOf(string pendingPath) =>
        IsPending(pendingPath) ? pendingPath[PendingFolder.Length..] : throw new ArgumentException("Not a pending copy's path.", nameof(pendingPath));
}
