using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Weesite.Content;
using Weesite.Web.Theming;

namespace Weesite.Web.Tests;

/// <summary>The System/Light/Dark switch and a site's theme overrides.</summary>
[ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
internal sealed partial class ThemeTests(SharedSite shared)
{
    [Test]
    public async Task Theme_css_takes_known_tokens_and_real_colours_only()
    {
        var site = new SiteSettings
        {
            Theme = new ThemeSettings
            {
                Light = new Dictionary<string, string> { ["accent"] = "#0055AA", ["link"] = "oklch(45% 0.2 260)", ["text"] = "red;}body{display:none", ["evil"] = "#000" },
                Dark = new Dictionary<string, string> { ["accent"] = "rgb(120 170 255)", ["comment-editor"] = "#f5a3cf" },
            },
        };

        var theme = ThemeStylesheet.Build(site)!;

        await Assert.That(theme.Css).Contains("--color-accent-light: #0055AA;");
        await Assert.That(theme.Css).Contains("--color-link-light: oklch(45% 0.2 260);");
        await Assert.That(theme.Css).Contains("--color-accent-dark: rgb(120 170 255);");
        await Assert.That(theme.Css).Contains("--color-comment-editor-dark: #f5a3cf;");
        await Assert.That(theme.Css).DoesNotContain("display");
        await Assert.That(theme.Css).DoesNotContain("evil");
        await Assert.That(theme.Problems.Count).IsEqualTo(2);
        await Assert.That(theme.Url).IsEqualTo($"/theme.{theme.Hash}.css");
    }

    [Test]
    public async Task No_theme_means_no_stylesheet() =>
        await Assert.That(ThemeStylesheet.Build(SiteSettings.Empty)).IsNull();

    [Test]
    public async Task Switch_sets_the_cookie_and_the_page_renders_the_choice()
    {
        await using var factory = new SiteFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

        var home = await client.GetStringAsync(new Uri("/blog", UriKind.Relative));
        await Assert.That(home).Contains("<html lang=\"en\">");

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["mode"] = "dark",
            ["returnUrl"] = "/blog",
        });
        using var post = await client.PostAsync(new Uri("/theme", UriKind.Relative), form);

        await Assert.That(post.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(post.Headers.Location?.ToString()).IsEqualTo("/blog");
        await Assert.That(post.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith("theme=dark", StringComparison.Ordinal))).IsTrue();

        var after = await client.GetStringAsync(new Uri("/blog", UriKind.Relative));
        await Assert.That(after).Contains("data-theme=\"dark\"");
        await Assert.That(after).Contains("value=\"dark\" aria-pressed=\"true\"");
    }

    [Test]
    [Arguments("/\t/example.com", "/")]
    [Arguments("/blog\u001b", "/")]
    [Arguments("//example.com", "/")]
    [Arguments("/blog?q=x", "/blog?q=x")]
    public async Task Switch_goes_back_only_to_a_local_address(string returnUrl, string location)
    {
        // F-0246: a control character passed the check, and LocalRedirect threw: a 500.
        var factory = shared.Factory;
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["mode"] = "dark", ["returnUrl"] = returnUrl });

        using var post = await client.PostAsync(new Uri("/theme", UriKind.Relative), form);

        await Assert.That(post.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(post.Headers.Location?.ToString()).IsEqualTo(location);
    }

    [Test]
    public async Task Switch_on_a_not_found_page_goes_back_to_the_address_asked_for()
    {
        // F-0246: the re-executed 404 page posted /not-found, so a visitor without JavaScript
        // landed on that page, which answers 200.
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri("/blog/2024/old-link?from=mail", UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(html).Contains("name=\"returnUrl\" value=\"/blog/2024/old-link?from=mail\"");
    }

    [Test]
    public async Task The_component_gets_no_content_and_the_cookie()
    {
        await using var factory = new SiteFactory();
        using var client = factory.CreateClient(new() { AllowAutoRedirect = false });
        using var form = new FormUrlEncodedContent(new Dictionary<string, string> { ["mode"] = "light", ["returnUrl"] = "/blog" });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/theme", UriKind.Relative)) { Content = form };
        request.Headers.Accept.ParseAdd("application/json");

        using var response = await client.SendAsync(request);
        var page = await client.GetStringAsync(new Uri("/", UriKind.Relative));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.NoContent);
        await Assert.That(response.Headers.GetValues("Set-Cookie").Any(c => c.StartsWith("theme=light", StringComparison.Ordinal))).IsTrue();
        await Assert.That(page).Contains("<ws-theme-switch><form class=\"theme-switch\"");
    }

    [Test]
    [Arguments("/")]
    [Arguments("/blog/hello-world")]
    [Arguments("/search?q=rendering")]
    public async Task Public_pages_carry_no_antiforgery_token_and_stay_cacheable(string path)
    {
        // An antiforgery token makes ASP.NET Core send no-store; the theme switch doesn't need one (F-0032).
        var factory = shared.Factory;
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        var html = await response.Content.ReadAsStringAsync();

        await Assert.That(html).DoesNotContain("__RequestVerificationToken");
        await Assert.That(response.Headers.CacheControl?.NoStore ?? false).IsFalse();
    }

    [Test]
    public async Task Site_theme_is_linked_and_served_immutable()
    {
        var content = CopySeedWithTheme();
        try
        {
            await using var factory = new SiteFactory(content);
            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

            var html = await client.GetStringAsync(new Uri("/", UriKind.Relative));
            var url = ThemeLink().Match(html).Groups[1].Value;
            await Assert.That(url).StartsWith("/theme.");

            using var css = await client.GetAsync(new Uri(url, UriKind.Relative));
            await Assert.That(css.StatusCode).IsEqualTo(HttpStatusCode.OK);
            await Assert.That(css.Content.Headers.ContentType?.MediaType).IsEqualTo("text/css");
            await Assert.That(css.Headers.CacheControl?.ToString()).IsEqualTo("public, max-age=31536000, immutable");
            await Assert.That(await css.Content.ReadAsStringAsync()).Contains("--color-accent-light: #0b6e4f;");

            using var stale = await client.GetAsync(new Uri("/theme.0000000000.css", UriKind.Relative));
            await Assert.That(stale.Headers.Location?.ToString()).IsEqualTo(url);
        }
        finally
        {
            Directory.Delete(content, recursive: true);
        }
    }

    private static string CopySeedWithTheme()
    {
        var target = Path.Combine(Path.GetTempPath(), "weesite-theme-" + Guid.NewGuid().ToString("N"));
        foreach (var file in Directory.EnumerateFiles(SiteFactory.SeedPath, "*", SearchOption.AllDirectories))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(SiteFactory.SeedPath, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        var settingsFile = Path.Combine(target, "settings", "site.json");
        var settings = JsonNode.Parse(File.ReadAllText(settingsFile))!;
        settings["theme"] = new JsonObject { ["light"] = new JsonObject { ["accent"] = "#0b6e4f" } };
        File.WriteAllText(settingsFile, settings.ToJsonString());
        return target;
    }


    [GeneratedRegex("<link rel=\"stylesheet\" href=\"(/theme\\.[0-9a-f]{10}\\.css)\"", RegexOptions.NonBacktracking)]
    private static partial Regex ThemeLink();
}
