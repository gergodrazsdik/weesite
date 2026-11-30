using System.Globalization;
using System.Resources;
using System.Text.Json;
using System.Text.Json.Nodes;
using Weesite.Content;

namespace Weesite.Web.Seo;

/// <summary>
/// schema.org JSON-LD: <c>BlogPosting</c> for posts (with a <c>Person</c> author) and their
/// <c>BreadcrumbList</c>, <c>ProfilePage</c> for the About page, <c>WebPage</c> for other pages and
/// <c>WebSite</c> for the home page. It goes into a
/// <c>&lt;script type="application/ld+json"&gt;</c> data block, which browsers never run; the
/// serializer escapes <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c>, so text can't close the element.
/// </summary>
internal static class JsonLd
{
    /// <summary>The slug of the page that's about the site's author, a <c>ProfilePage</c> (F-0342).</summary>
    public const string AboutSlug = "about";

    private const string Context = "https://schema.org";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private static readonly ResourceManager Resources = new("Weesite.Web.Resources.PublicResource", typeof(PublicResource).Assembly);

    /// <summary>Builds the JSON-LD for a page.</summary>
    /// <param name="site">The site settings.</param>
    /// <param name="item">The post or page, or null.</param>
    /// <param name="isHome">Whether this is the home page (gets <c>WebSite</c> when there's no item).</param>
    /// <param name="url">The page's canonical URL.</param>
    /// <param name="origin">The site's origin.</param>
    /// <param name="imageUrl">The Open Graph image's absolute URL.</param>
    /// <returns>The JSON, or null when the page has none.</returns>
    public static string? For(SiteSettings site, ContentItem? item, bool isHome, string url, string origin, string imageUrl)
    {
        ArgumentNullException.ThrowIfNull(site);
        var data = item switch
        {
            { Kind: ContentKind.Post } post => Post(site, post, url, origin, imageUrl),
            { Kind: ContentKind.Page } page => Page(site, page, url),
            null when isHome => Thing("WebSite", site.Name, site.Tagline, origin + "/", site.Language),
            _ => (JsonObject?)null,
        };
        return data?.ToJsonString(Options);
    }

    private static JsonObject Thing(string type, string name, string? description, string url, string language)
    {
        var data = new JsonObject
        {
            ["@context"] = Context,
            ["@type"] = type,
            ["name"] = name,
            ["url"] = url,
            ["inLanguage"] = language,
        };
        if (description is not null)
        {
            data["description"] = description;
        }

        return data;
    }

    // A page says when it last changed where that's known (F-0342). The About page is the profile
    // of the site's author, the page's own or the site's first, as the page's meta tags name.
    private static JsonObject Page(SiteSettings site, ContentItem page, string url)
    {
        var author = !page.IsSpecial && string.Equals(page.Slug, AboutSlug, StringComparison.Ordinal)
            ? site.FindAuthor(page.AuthorId) ?? (site.Authors.Count > 0 ? site.Authors[0] : null)
            : null;
        var data = Thing(author is null ? "WebPage" : "ProfilePage", page.Title, page.Description, url, page.Language);
        if (ContentUrls.Modified(page) is { } modified)
        {
            data["dateModified"] = modified;
        }

        if (author is not null)
        {
            data["mainEntity"] = Person(author, withBio: true);
        }

        return data;
    }

    // The post and its breadcrumbs, as the page shows them: blog, the year, the post (F-0342).
    private static JsonObject Post(SiteSettings site, ContentItem post, string url, string origin, string imageUrl)
    {
        var data = new JsonObject
        {
            ["@type"] = "BlogPosting",
            ["headline"] = post.Title,
            ["url"] = url,
            ["mainEntityOfPage"] = url,
            ["image"] = imageUrl,
            ["inLanguage"] = post.Language,
            ["wordCount"] = Weesite.Content.Markdown.MarkdownRenderer.CountWords(post.PlainText),
        };
        if (post.Description is { } description)
        {
            data["description"] = description;
        }

        // Dates as the front matter has them, without a time of day it doesn't say (F-0342).
        if (post.Date is { } date)
        {
            data["datePublished"] = ContentUrls.Day(date);
        }

        if (ContentUrls.Modified(post) is { } modified)
        {
            data["dateModified"] = modified;
        }

        if (post.Tags.Count > 0)
        {
            data["keywords"] = new JsonArray([.. post.Tags.Select(t => (JsonNode)t)]);
        }

        if (site.FindAuthor(post.AuthorId) is { } author)
        {
            data["author"] = Person(author, withBio: false);
        }

        return new JsonObject
        {
            ["@context"] = Context,
            ["@graph"] = new JsonArray(data, Breadcrumbs(post, url, origin)),
        };
    }

    private static JsonObject Breadcrumbs(ContentItem post, string url, string origin)
    {
        var crumbs = new JsonArray();
        void Crumb(string name, string item) => crumbs.Add(new JsonObject
        {
            ["@type"] = "ListItem",
            ["position"] = crumbs.Count + 1,
            ["name"] = name,
            ["item"] = item,
        });

        Crumb(Resources.GetString("CrumbBlog", CultureInfo.CurrentUICulture) ?? "blog", origin + "/blog");
        if (post.Date is { } date)
        {
            var year = date.Year.ToString(CultureInfo.InvariantCulture);
            Crumb(year, $"{origin}/blog#y{year}");
        }

        Crumb(post.Title, url);
        return new JsonObject { ["@type"] = "BreadcrumbList", ["itemListElement"] = crumbs };
    }

    // The author's web pages are their url and sameAs; a mailto: link is neither.
    private static JsonObject Person(Author author, bool withBio)
    {
        var person = new JsonObject { ["@type"] = "Person", ["name"] = author.Name };
        if (withBio && !string.IsNullOrWhiteSpace(author.Bio))
        {
            person["description"] = author.Bio;
        }

        List<string> links = [.. author.Links
            .Select(l => l.Address)
            .OfType<Uri>()
            .Where(a => a.Scheme is "http" or "https")
            .Select(a => a.ToString())];
        if (links.Count > 0)
        {
            person["url"] = links[0];
            person["sameAs"] = new JsonArray([.. links.Select(l => (JsonNode)l)]);
        }

        return person;
    }
}
