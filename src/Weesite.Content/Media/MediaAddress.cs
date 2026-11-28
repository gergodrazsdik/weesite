namespace Weesite.Content.Media;

/// <summary>
/// A media file's site-relative address, <c>/media/{name}</c> (T-0207): one rule for which file an
/// address names, instead of each caller cutting the prefix off as it saw fit.
/// </summary>
public static class MediaAddress
{
    /// <summary>The path every media address starts with.</summary>
    public const string Prefix = "/media/";

    /// <summary>Gets a stored file's address.</summary>
    /// <param name="name">Its media name, such as <c>1a2b3c4d5e6f-sea.jpg</c>.</param>
    /// <returns>Such as <c>/media/1a2b3c4d5e6f-sea.jpg</c>.</returns>
    public static string Of(string name) => Prefix + name;

    /// <summary>
    /// Gets the media file an address names: exactly <c>/media/{name}</c>, as site settings hold it.
    /// Null for any other address, and for a name with a path, a query, a fragment or an escape in
    /// it, or <c>.</c> or <c>..</c>: none of those is a stored file.
    /// </summary>
    /// <param name="address">The address, such as <c>/media/1a2b3c4d5e6f-sea.jpg</c>.</param>
    /// <returns>The name, or null.</returns>
    public static string? NameOf(string? address) =>
        address is not null && address.StartsWith(Prefix, StringComparison.Ordinal)
            && address[Prefix.Length..] is { Length: > 0 } name
            && name is not ("." or "..")
            && name.IndexOfAny(['/', '\\', '%', '?', '#']) < 0
            ? name
            : null;

    /// <summary>Gets the media file a link in Markdown names, its query and fragment left off.</summary>
    /// <param name="link">The link, such as <c>/media/1a2b3c4d5e6f-report.pdf#page=2</c>.</param>
    /// <returns>The name, or null.</returns>
    public static string? NameOfLink(string? link) => NameOf(link?.Split('?', '#')[0]);
}
