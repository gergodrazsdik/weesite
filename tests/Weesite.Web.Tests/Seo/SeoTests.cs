using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content;
using Weesite.Web.Seo;

namespace Weesite.Web.Tests;

/// <summary>Canonical links, JSON-LD, robots.txt and the sitemap.</summary>
[ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
internal sealed partial class SeoTests(SharedSite shared)
{
    private static readonly XNamespace SitemapNs = "http://www.sitemaps.org/schemas/sitemap/0.9";

    private static readonly string[] SitePages = ["http://localhost/", "http://localhost/blog", "http://localhost/blog/tags"];

    [Test]
    [Arguments("/", "http://localhost/")]
    [Arguments("/blog", "http://localhost/blog")]
    [Arguments("/blog/hello-world?utm_source=x", "http://localhost/blog/hello-world")]
    [Arguments("/blog/tags/web", "http://localhost/blog/tags/web")]
    [Arguments("/about", "http://localhost/about")]
    public async Task Pages_have_a_canonical_link(string path, string canonical)
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));

        await Assert.That(html).Contains($"<link rel=\"canonical\" href=\"{canonical}\" />");
    }

    [Test]
    [Arguments("/blog/", "http://localhost/blog")]
    [Arguments("/blog/tags/", "http://localhost/blog/tags")]
    [Arguments("/blog/tags/web/", "http://localhost/blog/tags/web")]
    [Arguments("/Blog/Tags/", "http://localhost/blog/tags")]
    [Arguments("/blog/hello-world/", "http://localhost/blog/hello-world")]
    public async Task A_trailing_slash_is_not_part_of_the_canonical_address(string path, string canonical)
    {
        // F-0338: list pages took their address from the request, slash and all.
        using var client = shared.Factory.CreateClient();

        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));

        await Assert.That(html).Contains($"<link rel=\"canonical\" href=\"{canonical}\" />");
        await Assert.That(html).Contains($"<meta property=\"og:url\" content=\"{canonical}\" />");
    }

    [Test]
    public async Task Base_url_setting_makes_every_absolute_url_canonical()
    {
        await using var app = new SiteFactory();
        await using var factory = app.WithWebHostBuilder(b => b.UseSetting("Site:BaseUrl", "https://example.com/"));
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));
        var robots = await client.GetStringAsync(new Uri("/robots.txt", UriKind.Relative));

        await Assert.That(html).Contains("<link rel=\"canonical\" href=\"https://example.com/blog/hello-world\" />");
        await Assert.That(html).Contains("<meta property=\"og:image\" content=\"https://example.com/og/");
        await Assert.That(html).Contains("href=\"https://example.com/feed.xml\"");
        await Assert.That(robots).Contains("Sitemap: https://example.com/sitemap.xml");
    }

    [Test]
    [Arguments("GET", "/blog/hello-world?page=2", HttpStatusCode.MovedPermanently)]
    [Arguments("GET", "/", HttpStatusCode.MovedPermanently)]
    [Arguments("POST", "/search", HttpStatusCode.PermanentRedirect)]
    public async Task Www_redirects_to_the_canonical_domain(string method, string path, HttpStatusCode status)
    {
        await using var app = new SiteFactory();
        await using var factory = app.WithWebHostBuilder(b => b.UseSetting("Site:BaseUrl", "https://example.com"));
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://www.example.com") });

        using var request = new HttpRequestMessage(new HttpMethod(method), new Uri(path, UriKind.Relative));
        using var response = await client.SendAsync(request);

        await Assert.That(response.StatusCode).IsEqualTo(status);
        await Assert.That(response.Headers.Location?.ToString()).IsEqualTo("https://example.com" + path);
    }

    [Test]
    [Arguments("", "example.com")]
    [Arguments("https://example.com", "ca-weesite-web.example.azurecontainerapps.io")]
    [Arguments("https://example.com", "example.com")]
    [Arguments("https://www.example.com", "www.example.com")]
    public async Task Other_hosts_are_served_as_they_are(string baseUrl, string host)
    {
        await using var app = new SiteFactory();
        await using var factory = app.WithWebHostBuilder(b => b.UseSetting("Site:BaseUrl", baseUrl));
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new Uri("https://" + host) });

        using var response = await client.GetAsync(new Uri("/blog/hello-world", UriKind.Relative));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
    }

    [Test]
    [Arguments("Production", null, true)]
    [Arguments("Production", "https://example.com", false)]
    [Arguments("Development", null, false)]
    public async Task Startup_warns_outside_development_without_a_base_url(string environment, string? baseUrl, bool warns)
    {
        // T-0177: without it, absolute links follow whatever host a request names.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Site:BaseUrl", baseUrl)]).Build();
        var host = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = environment };

        var warned = SiteUrls.WarnWithoutBaseUrl(configuration, host, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        await Assert.That(warned).IsEqualTo(warns);
    }

    [Test]
    [Arguments("example.com")]
    [Arguments("ftp://example.com")]
    [Arguments("https://example.com/?a=b")]
    public async Task Base_url_must_be_an_absolute_http_url(string value)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Site:BaseUrl", value)]).Build();

        await Assert.That(() => new SiteUrls(configuration)).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task A_post_without_a_summary_is_described_by_the_start_of_its_text()
    {
        // T-0119.
        using var copy = new SiteCopy();
        await File.WriteAllTextAsync(Path.Combine(copy.Root, "content", "posts", "no-summary.md"), "---\ntitle: No summary\nslug: no-summary\ndate: 2026-01-20\n---\nA post that says what it's about in its **first** sentence.\n");
        await using var factory = new SiteFactory(copy.Root);
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/blog/no-summary", UriKind.Relative));

        await Assert.That(html).Contains("<meta name=\"description\" content=\"A post that says what it&#x27;s about in its first sentence.\" />");
        await Assert.That(html).Contains("\"description\":\"A post that says what it");
    }

    [Test]
    public async Task A_tag_page_is_described_by_the_tags_description_or_one_of_its_own()
    {
        // T-0142: every tag page used to say the tagline; F-0339: those without a description still did.
        using var client = shared.Factory.CreateClient();
        var site = WebUtility.HtmlEncode(shared.Factory.Services.GetRequiredService<ContentCatalogProvider>().Current.Site.Name);

        var described = await client.GetStringAsync(new Uri("/blog/tags/web", UriKind.Relative));
        var plain = await client.GetStringAsync(new Uri("/blog/tags/notes", UriKind.Relative));

        await Assert.That(described).Contains("<meta name=\"description\" content=\"web pages: markup, CSS and accessibility\" />");
        await Assert.That(described).Contains("<meta property=\"og:description\" content=\"web pages: markup, CSS and accessibility\" />");
        await Assert.That(plain).Contains($"<meta name=\"description\" content=\"Posts tagged #notes on {site}, newest first, with a feed of their own for feed readers.\" />");
        await Assert.That(plain).Contains($"<meta property=\"og:description\" content=\"Posts tagged #notes on {site}, newest first, with a feed of their own for feed readers.\" />");
    }

    [Test]
    [Arguments("/blog", "All posts on {0}, newest first. Browse them by tag or follow them in a feed reader.")]
    [Arguments("/blog/tags", "The topics of the posts on {0}: every tag, with how many posts it has and a feed of its own.")]
    public async Task The_blog_and_tags_index_have_descriptions_of_their_own(string path, string description)
    {
        // F-0339: both used to say the site's tagline, as the home page does.
        using var client = shared.Factory.CreateClient();
        var site = shared.Factory.Services.GetRequiredService<ContentCatalogProvider>().Current.Site;
        var expected = WebUtility.HtmlEncode(string.Format(CultureInfo.InvariantCulture, description, site.Name));

        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));

        await Assert.That(html).Contains($"<meta name=\"description\" content=\"{expected}\" />");
        await Assert.That(html).Contains($"<meta property=\"og:description\" content=\"{expected}\" />");
        await Assert.That(html).DoesNotContain($"<meta name=\"description\" content=\"{WebUtility.HtmlEncode(site.Tagline)}\" />");
    }

    [Test]
    public async Task Post_has_blog_posting_json_ld_with_its_author()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));
        await Assert.That(json.RootElement.GetProperty("@context").GetString()).IsEqualTo("https://schema.org");
        var root = json.RootElement.GetProperty("@graph")[0];

        await Assert.That(root.GetProperty("@type").GetString()).IsEqualTo("BlogPosting");
        await Assert.That(root.GetProperty("headline").GetString()).IsEqualTo("Hello, world");
        await Assert.That(root.GetProperty("url").GetString()).IsEqualTo("http://localhost/blog/hello-world");
        // The date as written, with no time of day it doesn't have (F-0342).
        await Assert.That(root.GetProperty("datePublished").GetString()).IsEqualTo("2026-01-15");
        await Assert.That(root.GetProperty("dateModified").GetString()).IsEqualTo("2026-01-15");
        await Assert.That(root.GetProperty("author").GetProperty("@type").GetString()).IsEqualTo("Person");
        await Assert.That(root.GetProperty("author").GetProperty("name").GetString()).IsEqualTo("Example Author");
        await Assert.That(root.GetProperty("author").GetProperty("url").GetString()).IsEqualTo("https://example.com/");
        await Assert.That(root.GetProperty("keywords").EnumerateArray().Select(k => k.GetString() ?? "")).IsEquivalentTo(["welcome", "weesite"]);
        await Assert.That(root.GetProperty("image").GetString()).StartsWith("http://localhost/og/");
    }

    [Test]
    public async Task Post_json_ld_modified_is_its_updated_date()
    {
        using var client = shared.Factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/blog/encrypting-opentofu-state-with-key-vault", UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));
        var post = json.RootElement.GetProperty("@graph")[0];

        await Assert.That(post.GetProperty("dateModified").GetString()).IsEqualTo("2026-05-01");
        await Assert.That(post.GetProperty("datePublished").GetString()).IsNotEqualTo("2026-05-01");
    }

    [Test]
    public async Task Post_has_breadcrumbs_as_the_page_shows_them()
    {
        // F-0342: blog, the year, the post.
        using var client = shared.Factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/blog/hello-world", UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));
        var crumbs = json.RootElement.GetProperty("@graph")[1];
        var items = crumbs.GetProperty("itemListElement").EnumerateArray()
            .Select(c => $"{c.GetProperty("position").GetInt32()} {c.GetProperty("name").GetString()} {c.GetProperty("item").GetString()}");

        await Assert.That(crumbs.GetProperty("@type").GetString()).IsEqualTo("BreadcrumbList");
        await Assert.That(string.Join("\n", items)).IsEqualTo(
            "1 blog http://localhost/blog\n2 2026 http://localhost/blog#y2026\n3 Hello, world http://localhost/blog/hello-world");
        await Assert.That(html).Contains("<a href=\"/blog#y2026\">2026</a>");
    }

    [Test]
    public async Task About_page_is_the_profile_of_the_sites_author()
    {
        // F-0342: a ProfilePage whose main entity is the author, not a plain WebPage.
        using var client = shared.Factory.CreateClient();

        var html = await client.GetStringAsync(new Uri("/about", UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));
        var root = json.RootElement;
        var person = root.GetProperty("mainEntity");

        await Assert.That(root.GetProperty("@type").GetString()).IsEqualTo("ProfilePage");
        await Assert.That(root.GetProperty("name").GetString()).IsEqualTo("About");
        await Assert.That(person.GetProperty("@type").GetString()).IsEqualTo("Person");
        await Assert.That(person.GetProperty("name").GetString()).IsEqualTo("Example Author");
        await Assert.That(person.GetProperty("description").GetString()).IsEqualTo("Writes the sample posts.");
        await Assert.That(person.GetProperty("sameAs")[0].GetString()).IsEqualTo("https://example.com/");
    }

    [Test]
    public async Task A_page_without_dates_says_when_its_file_was_saved()
    {
        // F-0342: the sitemap's lastmod and the JSON-LD's dateModified, from the stored file.
        using var client = shared.Factory.CreateClient();
        var saved = ContentUrls.Moment(File.GetLastWriteTimeUtc(Path.Combine(SiteFactory.SeedPath, "content", "pages", "typography.md")));

        var html = await client.GetStringAsync(new Uri("/typography", UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));

        await Assert.That(json.RootElement.GetProperty("@type").GetString()).IsEqualTo("WebPage");
        await Assert.That(json.RootElement.GetProperty("dateModified").GetString()).IsEqualTo(saved);
    }

    [Test]
    public async Task Modified_prefers_the_front_matter_to_the_saved_time()
    {
        var saved = new DateTimeOffset(2026, 3, 4, 10, 30, 15, TimeSpan.FromHours(2));
        ContentItem Page(DateOnly? updated) => new(ContentKind.Page, "x", "X", "en", "", "pages/x.md") { Updated = updated, SavedAt = saved };

        await Assert.That(ContentUrls.Modified(Page(null))).IsEqualTo("2026-03-04T08:30:15Z");
        await Assert.That(ContentUrls.Modified(Page(new DateOnly(2026, 2, 1)))).IsEqualTo("2026-02-01");
        await Assert.That(ContentUrls.Modified(Page(null) with { SavedAt = null })).IsNull();
    }

    [Test]
    public async Task Profile_links_are_web_pages_only()
    {
        var site = SiteSettings.Empty with
        {
            Authors = [new() { Id = "a", Name = "A", Links = [new() { Label = "Mail", Address = new Uri("mailto:a@example.com") }, new() { Label = "Web", Address = new Uri("https://example.com/a") }] }],
        };
        var about = new ContentItem(ContentKind.Page, JsonLd.AboutSlug, "About", "en", "", "pages/about.md");

        using var json = JsonDocument.Parse(JsonLd.For(site, about, false, "https://example.com/about", "https://example.com", "https://example.com/og/x.png")!);
        var person = json.RootElement.GetProperty("mainEntity");

        await Assert.That(person.GetProperty("url").GetString()).IsEqualTo("https://example.com/a");
        await Assert.That(person.GetProperty("sameAs").GetArrayLength()).IsEqualTo(1);
    }

    [Test]
    [Arguments("/", "WebSite")]
    [Arguments("/typography", "WebPage")]
    [Arguments("/about", "ProfilePage")]
    public async Task Home_and_pages_have_json_ld(string path, string type)
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        var html = await client.GetStringAsync(new Uri(path, UriKind.Relative));
        using var json = JsonDocument.Parse(JsonLdOf(html));

        await Assert.That(json.RootElement.GetProperty("@type").GetString()).IsEqualTo(type);
    }

    [Test]
    public async Task Json_ld_text_cannot_close_the_script_element()
    {
        var item = new ContentItem(ContentKind.Page, "x", "</script><script>alert(1)</script>", "en", "", "x.md");

        var json = JsonLd.For(SiteSettings.Empty, item, false, "https://example.com/x", "https://example.com", "https://example.com/og/x.png")!;

        await Assert.That(json).DoesNotContain("<");
        await Assert.That(JsonElement.Parse(json).GetProperty("name").GetString()).IsEqualTo(item.Title);
    }

    [Test]
    public async Task Robots_allows_every_crawler_and_points_at_the_sitemap()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/robots.txt", UriKind.Relative));
        var text = await response.Content.ReadAsStringAsync();

        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/plain");
        await Assert.That(text).IsEqualTo("User-agent: *\nAllow: /\nDisallow: /admin\n\nSitemap: http://localhost/sitemap.xml\n");
    }

    [Test]
    public async Task Robots_disallows_everything_with_noindex()
    {
        await using var app = new SiteFactory();
        await using var factory = app.WithWebHostBuilder(b => b.UseSetting("Site:NoIndex", "true"));
        using var client = factory.CreateClient();

        var text = await client.GetStringAsync(new Uri("/robots.txt", UriKind.Relative));

        await Assert.That(text).IsEqualTo("User-agent: *\nDisallow: /\n");
    }

    [Test]
    public async Task Sitemap_lists_home_blog_posts_pages_and_tags()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/sitemap.xml", UriKind.Relative));
        var xml = XDocument.Parse(await response.Content.ReadAsStringAsync());
        var urls = xml.Root!.Elements(SitemapNs + "url")
            .ToDictionary(u => u.Element(SitemapNs + "loc")!.Value, u => u.Element(SitemapNs + "lastmod")?.Value);

        await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/xml");
        // Every post, page and tag of the sample site, plus home, blog and the tag index.
        var catalog = factory.Services.GetRequiredService<ContentCatalogProvider>().Current;
        var expected = SitePages
            .Concat(catalog.Posts.Select(p => $"http://localhost/blog/{Uri.EscapeDataString(p.Slug)}"))
            .Concat(catalog.Pages.Select(p => $"http://localhost/{p.Slug}"))
            .Concat(catalog.SpecialPages.Where(p => p.SpecialAddress is not null).Select(p => $"http://localhost/{p.SpecialAddress}"))
            .Concat(catalog.Tags.Keys.Select(t => $"http://localhost/blog/tags/{t}"));
        await Assert.That(urls.Keys).IsEquivalentTo(expected);
        await Assert.That(urls["http://localhost/blog/hello-world"]).IsEqualTo("2026-01-15");
        await Assert.That(urls["http://localhost/blog/encrypting-opentofu-state-with-key-vault"]).IsEqualTo("2026-05-01");
        await Assert.That(urls["http://localhost/"]).IsEqualTo("2026-10-12");
        // A page without dates: when its file was saved (F-0342).
        var about = File.GetLastWriteTimeUtc(Path.Combine(SiteFactory.SeedPath, "content", "pages", "about.md"));
        await Assert.That(urls["http://localhost/about"]).IsEqualTo(ContentUrls.Moment(about));
    }

    [Test]
    public async Task Not_found_is_still_a_404()
    {
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/sitemap.xml/extra", UriKind.Relative));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    private static string JsonLdOf(string html) => JsonLdScript().Match(html).Groups[1].Value;

    [GeneratedRegex("<script type=\"application/ld\\+json\">(.*?)</script>", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex JsonLdScript();
}
