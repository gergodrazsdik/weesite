using System.Text;
using System.Text.RegularExpressions;
using Weesite.Content;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>
/// Plain-text views of the site for agents: one item as Markdown, the <c>llms.txt</c> index and
/// <c>llms-full.txt</c> with everything (<see href="https://llmstxt.org/">llmstxt.org</see>).
/// Site-relative links are made absolute, so the text stands on its own.
/// </summary>
internal static partial class AgentText
{
    /// <summary>The slug whose <c>.md</c> address gives the home page's text, when Site settings show a page there.</summary>
    private const string HomeSlug = "index";

    /// <summary>Gets the path of an item's Markdown version.</summary>
    /// <param name="item">The post or page.</param>
    /// <returns>Such as <c>/blog/hello-world.md</c>; <c>/index.md</c> for the page shown on the home page.</returns>
    public static string MarkdownPath(ContentItem item)
    {
        var path = ContentUrls.PathOf(item);
        return path == "/" ? "/" + HomeSlug + ".md" : path + ".md";
    }

    /// <summary>
    /// Gets the published pages the site shows at an address: the pages, then the special pages
    /// Site settings place (privacy, terms, contact, the home page) (F-0233).
    /// </summary>
    /// <param name="catalog">The content.</param>
    /// <returns>The pages.</returns>
    public static IEnumerable<ContentItem> PublicPages(ContentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.Pages.Concat(catalog.SpecialPages.Where(p => p.SpecialAddress is not null));
    }

    /// <summary>
    /// Finds a published page by the slug in its address: a page's own, or the address Site settings
    /// give a special page (<c>privacy</c>, <c>terms</c>, <c>contact</c>), so their <c>.md</c>
    /// versions and the tools find them too (F-0233). Empty, or <c>index</c> when no page has that
    /// slug, is the page shown on the home page.
    /// </summary>
    /// <param name="catalog">The content.</param>
    /// <param name="slug">The slug, without slashes.</param>
    /// <returns>The page, or null.</returns>
    public static ContentItem? FindPublicPage(ContentCatalog catalog, string slug)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(slug);
        if (slug.Length > 0 && catalog.FindPage(slug) is { } page)
        {
            return page;
        }

        var address = slug == HomeSlug ? "" : slug;
        return catalog.SpecialPages.FirstOrDefault(p => p.SpecialAddress == address);
    }

    /// <summary>Renders an item as a Markdown document: front matter, title, body.</summary>
    /// <param name="item">The post or page.</param>
    /// <param name="site">The site settings.</param>
    /// <param name="origin">The site's origin.</param>
    /// <returns>The document.</returns>
    public static string Markdown(ContentItem item, SiteSettings site, string origin)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(site);
        var text = new StringBuilder();
        text.Append("---\n");
        Field(text, "title", item.Title);
        Field(text, "url", origin + ContentUrls.PathOf(item));
        if (item.Date is { } date)
        {
            Field(text, "date", ContentDates.Iso(date));
        }

        if (item.Updated is { } updated)
        {
            Field(text, "updated", ContentDates.Iso(updated));
        }

        if (site.FindAuthor(item.AuthorId) is { } author)
        {
            Field(text, "author", author.Name);
        }

        if (item.Tags.Count > 0)
        {
            text.Append("tags: [").AppendJoin(", ", item.Tags.Select(Quoted)).Append("]\n");
        }

        if (item.Summary is { } summary)
        {
            Field(text, "summary", summary);
        }

        Field(text, "language", item.Language);
        text.Append("---\n\n# ").Append(item.Title).Append("\n\n");
        text.Append(AbsoluteLinks(item.Markdown.Trim(), origin)).Append('\n');
        return text.ToString();
    }

    /// <summary>Renders <c>llms.txt</c>: the site, then its posts and pages, linked to their Markdown.</summary>
    /// <param name="catalog">The content.</param>
    /// <param name="origin">The site's origin.</param>
    /// <returns>The index.</returns>
    public static string Index(ContentCatalog catalog, string origin)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var site = catalog.Site;
        var text = new StringBuilder();
        text.Append("# ").Append(site.Name).Append("\n\n");
        if (site.Tagline is { } tagline)
        {
            text.Append("> ").Append(tagline).Append("\n\n");
        }

        if (site.Authors.Count > 0)
        {
            // Each name once (F-0342): two authors can share a name, as an author profile and the
            // settings' entry for the same person can.
            text.Append("By ").AppendJoin(", ", site.Authors.Select(a => a.Name).Distinct(StringComparer.Ordinal)).Append(". ");
        }

        text.Append("Every post and page is also available as Markdown: add `.md` to its URL, or ask for `text/markdown` in the `Accept` header.\n");

        Section(text, "Posts", catalog.Posts, origin);
        Section(text, "Pages", [.. PublicPages(catalog)], origin);

        text.Append("\n## Optional\n\n");
        text.Append("- [Everything in one file](").Append(origin).Append("/llms-full.txt): every post and page as Markdown\n");
        text.Append("- [Atom feed](").Append(origin).Append("/feed.xml): the newest posts\n");
        text.Append("- [JSON Feed](").Append(origin).Append("/feed.json): the newest posts\n");
        text.Append("- [Sitemap](").Append(origin).Append("/sitemap.xml): every URL\n");
        text.Append("- [MCP server](").Append(origin).Append("/mcp): Streamable HTTP, stateless; tools `search_content`, `get_content`, `list_content`\n");
        return text.ToString();
    }

    /// <summary>Renders <c>llms-full.txt</c>: every post (newest first), then every page, as Markdown.</summary>
    /// <param name="catalog">The content.</param>
    /// <param name="origin">The site's origin.</param>
    /// <returns>The text.</returns>
    public static string Full(ContentCatalog catalog, string origin)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var text = new StringBuilder();
        text.Append("# ").Append(catalog.Site.Name).Append("\n\n");
        if (catalog.Site.Tagline is { } tagline)
        {
            text.Append("> ").Append(tagline).Append("\n\n");
        }

        foreach (var item in catalog.Posts.Concat(PublicPages(catalog)))
        {
            text.Append('\n').Append(Markdown(item, catalog.Site, origin));
        }

        return text.ToString();
    }

    /// <summary>Makes site-relative Markdown links and images absolute.</summary>
    /// <param name="markdown">The Markdown.</param>
    /// <param name="origin">The site's origin.</param>
    /// <returns>The Markdown with absolute links.</returns>
    public static string AbsoluteLinks(string markdown, string origin) =>
        SiteRelativeLink().Replace(markdown, m => m.Groups["start"].Value + origin + "/" + m.Groups["next"].Value);

    // "](/x" and "]: /x", but not "](//host/x", which is already on another host (F-0116).
    [GeneratedRegex(@"(?<start>\]\(|\]: )/(?<next>[^/]|$)", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | RegexOptions.Multiline)]
    private static partial Regex SiteRelativeLink();

    private static void Section(StringBuilder text, string title, IReadOnlyList<ContentItem> items, string origin)
    {
        if (items.Count == 0)
        {
            return;
        }

        text.Append("\n## ").Append(title).Append("\n\n");
        foreach (var item in items)
        {
            text.Append("- [").Append(item.Title).Append("](").Append(origin).Append(MarkdownPath(item)).Append(')');
            if (item.Summary is { } summary)
            {
                text.Append(": ").Append(summary);
            }

            text.Append('\n');
        }
    }

    // A YAML scalar, double-quoted when it could be misread: punctuation YAML gives meaning to, a
    // leading dash, question mark or space, and words YAML reads as numbers, booleans or null
    // (2024, true, null, ~) (F-0116).
    private static void Field(StringBuilder text, string name, string value) =>
        text.Append(name).Append(": ").Append(Quoted(value)).Append('\n');

    private static string Quoted(string value)
    {
        var plain = value.Length > 0
            && value.IndexOfAny([':', '#', '"', '\'', '[', ']', '{', '}', ',', '&', '*', '!', '|', '>', '%', '@', '`', '\n']) < 0
            && value.Trim() == value
            && value[0] is not ('-' or '?')
            && !NotText().IsMatch(value);
        return plain
            ? value
            : '"' + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal) + '"';
    }

    // What YAML would read as something other than text.
    [GeneratedRegex("^(?:[-+]?(?:[0-9][0-9_]*(?:\\.[0-9]*)?|\\.[0-9]+)(?:[eE][-+]?[0-9]+)?|0x[0-9a-fA-F]+|0o[0-7]+|[-+]?\\.(?:inf|Inf|INF)|\\.(?:nan|NaN|NAN)|~|null|Null|NULL|true|True|TRUE|false|False|FALSE|yes|Yes|YES|no|No|NO|on|On|ON|off|Off|OFF|y|Y|n|N)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex NotText();
}
