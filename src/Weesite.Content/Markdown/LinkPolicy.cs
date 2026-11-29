using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Weesite.Content.Media;

namespace Weesite.Content.Markdown;

/// <summary>
/// The rules for links and images in posts and pages: the schemes a link may use, the addresses
/// an image may load, what the site warns about (F-0145), and which links to stored files
/// download rather than open.
/// </summary>
internal static class LinkPolicy
{
    private static readonly string[] AllowedSchemes = ["http", "https", "mailto"];

    // Marks a link or image whose address was dropped: it renders as its text.
    internal static readonly object Unsafe = new();

    // The problem a link with a scheme the site doesn't allow gets: links, images and autolinks
    // alike (F-0299).
    internal static string ShowsAsText(string kind, string? url) =>
        $"{kind} {url} shows as text: only http, https and mailto links, and paths on this site, are allowed";

    // A link or image the site won't show as written (F-0145): another scheme becomes text, and an
    // image needs alt text, a file that's in Media and no other site (the CSP allows only its own).
    internal static void Check(LinkInline link, MediaLookups? media, Action<MarkdownObject, string> problem, Action<MarkdownObject, string> noAlt)
    {
        if (!IsSafe(link.Url))
        {
            problem(link, ShowsAsText(link.IsImage ? "image" : "link", link.Url));
            link.Url = "";
            link.SetData(Unsafe, true);
            return;
        }

        var url = link.Url?.Trim() ?? "";

        // On the site, an image comes only from Media: any other address would have each reader's
        // browser request that page, signed in as they are (T-0122). That holds for a full address
        // too, which may be the site's own (T-0177): an image's path is one file under /media/,
        // whatever the host. Other sites' Media are a warning below.
        if (link.IsImage && url.Length > 0 && !IsMediaPath(url))
        {
            problem(link, $"image {url} shows as its alt text: images on the site come from Media");
            link.Url = "";
            link.SetData(Unsafe, true);
            return;
        }

        if (link.IsImage && string.IsNullOrWhiteSpace(AltText(link)))
        {
            noAlt(link, $"image {link.Url} has no alt text");
        }

        if (url.StartsWith(MediaAddress.Prefix, StringComparison.Ordinal) && media is not null
            && !(MediaAddress.NameOfLink(url) is { } name && media.Has(name)))
        {
            problem(link, $"{(link.IsImage ? "image" : "file")} {url} isn't in Media");
        }
        else if (!link.IsImage && url.Length > 0 && url[0] is not ('/' or '#' or '?') && !Uri.TryCreate(url, UriKind.Absolute, out _))
        {
            // Kept as written, but it resolves under the item's own address, and differently in
            // feeds and on the home page.
            problem(link, $"link {url} is relative: start a path on this site with /, such as /blog/a-post");
        }
        else if (link.IsImage && Uri.TryCreate(url, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            problem(link, $"image {url} is on another site and won't show: the site shows only images from its Media");
        }
    }

    // Whether an image address loads one file under /media/: a path on the site, or the path of a
    // full address (http, https or "//host"), read as browsers read it: slashes or backslashes after
    // the scheme, the host up to the next one. The file is one plain segment, so a browser can't
    // resolve it anywhere else ("..", an escaped dot or slash).
    internal static bool IsMediaPath(string url)
    {
        var path = url;
        if (!url.StartsWith('/', StringComparison.Ordinal) || url.StartsWith("//", StringComparison.Ordinal) || url.StartsWith("/\\", StringComparison.Ordinal))
        {
            var colon = url.IndexOf(':', StringComparison.Ordinal);
            var slash = url.IndexOfAny(['/', '\\']);
            var scheme = colon > 0 && (slash < 0 || colon < slash) ? url[..colon] : null;
            if (scheme is not null && !scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && !scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (scheme is null && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal))
            {
                return false;
            }

            var authority = url[(scheme is null ? 0 : colon + 1)..].TrimStart('/', '\\');
            var end = authority.IndexOfAny(['/', '\\', '?', '#']);
            path = end < 0 || authority[end] is '?' or '#' ? "/" : authority[end..];
        }

        return MediaAddress.NameOfLink(path) is not null;
    }

    internal static string AltText(LinkInline image) =>
        string.Concat(image.Descendants<LiteralInline>().Select(l => l.Content.ToString()));

    internal static bool IsSafe(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return true;
        }

        // Paths, fragments and queries on this site; "//host" keeps the page's http(s) scheme.
        var trimmed = url.Trim();
        if (trimmed[0] is '/' or '#' or '?')
        {
            return true;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute))
        {
            return AllowedSchemes.Contains(absolute.Scheme, StringComparer.OrdinalIgnoreCase);
        }

        // Relative paths such as "notes" or "../x" have no scheme; anything with a colon before
        // the first slash would be a scheme the check above didn't accept.
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        var slash = trimmed.IndexOf('/', StringComparison.Ordinal);
        return colon < 0 || (slash >= 0 && slash < colon);
    }

    // The types the media endpoint serves inline; everything else is an attachment.
    internal static bool OpensInline(string url)
    {
        var path = url.AsSpan();
        var end = path.IndexOfAny('?', '#');
        var extension = System.IO.Path.GetExtension(end < 0 ? path : path[..end]);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase) || extension.Equals(".avif", StringComparison.OrdinalIgnoreCase);
    }
}
