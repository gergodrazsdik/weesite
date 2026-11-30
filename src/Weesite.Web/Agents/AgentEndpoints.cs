using System.Text.RegularExpressions;
using Microsoft.Extensions.Primitives;
using Microsoft.Net.Http.Headers;
using Weesite.Content;
using Weesite.Web.Seo;

namespace Weesite.Web.Agents;

/// <summary>
/// Markdown for agents: <c>/llms.txt</c>, <c>/llms-full.txt</c>, <c>.md</c> versions of every post
/// and page, and content negotiation on their HTML URLs (<c>Accept: text/markdown</c>, with
/// <c>Vary: Accept</c> on every response from those URLs). Each Markdown answer for a post or page
/// names its HTML page as canonical in a <c>Link</c> header, so search engines index the page, not
/// the copy (F-0341).
/// </summary>
internal static partial class AgentEndpoints
{
    private const string MarkdownType = "text/markdown; charset=utf-8";

    /// <summary>Maps <c>/llms.txt</c>, <c>/llms-full.txt</c> and the <c>.md</c> URLs.</summary>
    /// <param name="app">The app.</param>
    public static void MapAgentText(this IEndpointRouteBuilder app)
    {
        app.MapGetAndHead("/llms.txt", (HttpContext context, ContentCatalogProvider content, SiteUrls urls) =>
            Text(context, AgentText.Index(content.Current, urls.Origin(context.Request)), "text/plain; charset=utf-8"));
        app.MapGetAndHead("/llms-full.txt", (HttpContext context, ContentCatalogProvider content, SiteUrls urls) =>
            Text(context, AgentText.Full(content.Current, urls.Origin(context.Request)), "text/plain; charset=utf-8"));
        app.MapGetAndHead("/blog/{slug}.md", (string slug, HttpContext context, ContentCatalogProvider content, SiteUrls urls) =>
            ItemMarkdown(context, content.Current, content.Current.FindPost(slug), urls));
        app.MapGetAndHead("/{slug}.md", (string slug, HttpContext context, ContentCatalogProvider content, SiteUrls urls) =>
            ItemMarkdown(context, content.Current, AgentText.FindPublicPage(content.Current, slug), urls));
    }

    /// <summary>
    /// Answers a post's or page's URL with Markdown when the client prefers it, and marks those
    /// responses as varying by <c>Accept</c> either way. Runs after the slug redirects.
    /// </summary>
    /// <param name="app">The app.</param>
    public static void UseMarkdownNegotiation(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var item = HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)
                ? FindItem(context)
                : null;
            if (item is null)
            {
                await next(context);
                return;
            }

            context.Response.Headers.Append(HeaderNames.Vary, HeaderNames.Accept);
            if (!PrefersMarkdown(context.Request.Headers.Accept))
            {
                await next(context);
                return;
            }

            var services = context.RequestServices;
            var catalog = services.GetRequiredService<ContentCatalogProvider>().Current;
            var origin = services.GetRequiredService<SiteUrls>().Origin(context.Request);
            await ItemText(context, item, catalog.Site, origin).ExecuteAsync(context);
        });

    /// <summary>
    /// Whether an <c>Accept</c> header asks for <c>text/markdown</c> at least as strongly as for
    /// <c>text/html</c>. Wildcards don't count: browsers send <c>*/*</c> and want HTML.
    /// </summary>
    /// <param name="accept">The header values.</param>
    /// <returns>True for Markdown.</returns>
    internal static bool PrefersMarkdown(StringValues accept)
    {
        if (!MediaTypeHeaderValue.TryParseList(accept, out var types))
        {
            return false;
        }

        double Quality(string type) => types
            .Where(t => t.MediaType.Equals(type, StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Quality ?? 1.0)
            .DefaultIfEmpty(0)
            .Max();

        var markdown = Quality("text/markdown");
        return markdown > 0 && markdown >= Quality("text/html");
    }

    private static ContentItem? FindItem(HttpContext context)
    {
        var catalog = context.RequestServices.GetRequiredService<ContentCatalogProvider>().Current;
        var path = context.Request.Path.Value ?? "";
        if (path is "" or "/")
        {
            // The page Site settings show on the home page, if any (F-0233).
            return AgentText.FindPublicPage(catalog, "");
        }

        var match = ItemPath().Match(path);
        if (!match.Success)
        {
            return null;
        }

        // Special pages too, at the addresses Site settings give them (F-0233). /index is a page's
        // own address only: the home page is at /.
        var slug = match.Groups["slug"].Value;
        return match.Groups["blog"].Success ? catalog.FindPost(slug)
            : catalog.FindPage(slug) ?? (Slugs.SpecialAddresses.Contains(slug) ? AgentText.FindPublicPage(catalog, slug) : null);
    }

    private static IResult ItemMarkdown(HttpContext context, ContentCatalog catalog, ContentItem? item, SiteUrls urls) =>
        item is null
            ? Results.NotFound()
            : ItemText(context, item, catalog.Site, urls.Origin(context.Request));

    // A post's or page's Markdown, with its HTML page as canonical (F-0341): the address the page's
    // <link rel="canonical"> has, which PathOf percent-encodes, as a header must be ASCII. Set
    // before the body, so the output cache keeps it with the answer.
    private static IResult ItemText(HttpContext context, ContentItem item, SiteSettings site, string origin)
    {
        var path = ContentUrls.PathOf(item);
        if (path.Length > 0)
        {
            context.Response.Headers.Append(HeaderNames.Link, $"<{origin}{path}>; rel=\"canonical\"");
        }

        return Text(context, AgentText.Markdown(item, site, origin), MarkdownType);
    }

    private static IResult Text(HttpContext context, string text, string contentType)
    {
        context.Response.Headers[HeaderNames.CacheControl] = Performance.ShortPublicCache;
        context.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        return Results.Text(text, contentType);
    }

    // Slugs in any script, as Slugs.IsValid takes them (F-0091 L1).
    [GeneratedRegex(@"^(?<blog>/blog)?/(?<slug>[\p{Ll}\p{Lo}\p{Lm}\p{Mn}\p{Mc}\p{Nd}]+(?:-[\p{Ll}\p{Lo}\p{Lm}\p{Mn}\p{Mc}\p{Nd}]+)*)$", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ItemPath();
}
