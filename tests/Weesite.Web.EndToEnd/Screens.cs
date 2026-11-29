using Microsoft.Playwright;
using TUnit.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// Screenshots of the key pages at phone and desktop width, light and dark, written to
/// artifacts/screens/ for people and agents to look at (`just screens`). They are not compared
/// pixel by pixel: fonts differ between machines and CI. Structure is checked in
/// <see cref="PageTests"/>.
/// </summary>
[Category("screens")]
[ClassDataSource<SiteServer>(Shared = SharedType.PerTestSession)]
internal sealed class Screens(SiteServer site) : BrowserTest
{
    private static readonly string OutputDirectory = Weesite.Tests.RepoPaths.Artifacts("screens");

    /// <summary>Gets the pages to capture: a file name and a path.</summary>
    /// <returns>Pairs of name and path.</returns>
    public static IEnumerable<(string Name, string Path)> Pages() =>
    [
        ("home", "/"),
        ("blog", "/blog"),
        ("post", "/blog/notes-on-static-rendering"),
        ("tag", "/blog/tags/web"),
        ("photo-post", "/blog/walking-the-south-coast-of-crete"),
        ("search", "/search?q=rendering"),
        ("search-filtered", "/search?q=alhambra&kind=pages"),
        ("page", "/about"),
        ("page-contents", "/privacy"),
        ("typography", "/typography"),
        ("not-found", "/no-such-page"),
        ("tags", "/blog/tags"),
        ("error", "/error"),
        ("sign-in", "/admin/sign-in"),
        ("contact", "/contact"),
    ];

    /// <summary>Gets the editor pages to capture, signed in as an admin.</summary>
    /// <returns>Pairs of name and path.</returns>
    public static IEnumerable<(string Name, string Path)> AdminPages() =>
    [
        ("admin-posts", "/admin/posts"),
        ("editor", "/admin/edit?path=posts%2Fnotes-on-static-rendering.md"),
        ("admin-media", "/admin/media"),
        ("admin-profile", "/admin/profile"),
        ("admin-settings", "/admin/settings"),
        ("admin-reset", "/admin/reset"),
        ("admin-reset-done", "/admin/reset?done=1&part=content&part=media&part=settings&part=search-index&part=comments&part=reactions&part=messages&part=analytics&part=imports"),
        ("admin-menu", "/admin/menu"),
        ("admin-theme", "/admin/theme"),
        ("admin-tags", "/admin/tags"),
        ("admin-tag-colours", "/admin/tags/suggest"),
        ("admin-pages", "/admin/pages"),
        ("admin-editors", "/admin/editors"),
        ("admin-audit", "/admin/audit"),
        ("admin-denied", "/admin/denied"),
        ("admin-forbidden", "/admin/forbidden"),
        ("admin-backup", "/admin/backup"),
        ("preview", "/admin/preview/post/notes-for-a-future-post"),
        ("admin-analytics", "/admin/analytics"),
        ("admin-analytics-posts", "/admin/analytics/posts"),
        ("admin-export", "/admin/export?path=posts%2Fnotes-on-static-rendering.md"),
        ("admin-delete", "/admin/delete?path=posts%2Fnotes-on-static-rendering.md"),
        ("admin-delete-media", "/admin/media/delete?name=0e3d1bf78702-diagram.svg"),
        ("admin-messages", "/admin/messages"),
        ("admin-comments", "/admin/comments"),
    ];

    /// <summary>Gets pages to capture without JavaScript, and whether signed in as an admin.</summary>
    /// <returns>Name, path and whether signed in.</returns>
    public static IEnumerable<(string Name, string Path, bool Admin)> NoScriptPages() =>
    [
        ("post-no-script", "/blog/notes-on-static-rendering", false),
        ("admin-messages-no-script", "/admin/messages", true),
        ("admin-messages-unconfirmed", "/admin/messages?unconfirmed=1", true),
    ];

    [Test]
    [MethodDataSource(nameof(AdminPages))]
    public async Task CaptureSignedIn((string Name, string Path) target) =>
        await CaptureAsync(target, new Dictionary<string, string> { ["X-Test-Role"] = "Admin" });

    [Test]
    [MethodDataSource(nameof(NoScriptPages))]
    public async Task CaptureWithoutScript((string Name, string Path, bool Admin) target) =>
        await CaptureAsync((target.Name, target.Path), target.Admin ? new Dictionary<string, string> { ["X-Test-Role"] = "Admin" } : null, script: false);

    [Test]
    [MethodDataSource(nameof(Pages))]
    public async Task Capture((string Name, string Path) target) => await CaptureAsync(target, null);

    /// <summary>
    /// A post and a page as printed (T-0074): print media at A4 width (794 px at 96 dpi), in the
    /// dark mode, which printing should ignore.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <param name="path">The page's path.</param>
    /// <returns>A task.</returns>
    [Test]
    [Arguments("post", "/blog/notes-on-static-rendering")]
    [Arguments("page", "/terms")]
    public async Task CapturePrinted(string name, string path)
    {
        Directory.CreateDirectory(OutputDirectory);
        await using var context = await Browser.NewOwnContextAsync(new()
        {
            ViewportSize = new() { Width = 794, Height = 1123 },
            ColorScheme = ColorScheme.Dark,
        });
        var page = await context.NewPageAsync();
        await page.OpenAsync(site.At(path));
        await page.EmulateMediaAsync(new() { Media = Media.Print });

        var file = Path.Combine(OutputDirectory, $"{name}-print.png");
        await page.ScreenshotAsync(new() { Path = file, FullPage = true });
        await Assert.That(File.Exists(file)).IsTrue();
    }

    private async Task CaptureAsync((string Name, string Path) target, Dictionary<string, string>? headers, bool script = true)
    {
        Directory.CreateDirectory(OutputDirectory);

        foreach (var width in new[] { 390, 1280 })
        {
            foreach (var (scheme, label) in new[] { (ColorScheme.Light, "light"), (ColorScheme.Dark, "dark") })
            {
                await using var context = await Browser.NewOwnContextAsync(new()
                {
                    ViewportSize = new() { Width = width, Height = 900 },
                    ColorScheme = scheme,
                    ExtraHTTPHeaders = headers,
                    JavaScriptEnabled = script,
                });
                var page = await context.NewPageAsync();
                await page.OpenAsync(site.At(target.Path));

                // A post's reactions show once their counts arrive (ADR 0011): wait for them.
                if (script && await page.Locator("ws-reactions").CountAsync() > 0)
                {
                    await Assertions.Expect(page.Locator("ws-reactions")).ToBeVisibleAsync();
                }

                // And the comment form once the script knows the post takes comments.
                if (script && await page.Locator("ws-comments").CountAsync() > 0)
                {
                    await Assertions.Expect(page.Locator("ws-comments form")).ToBeVisibleAsync();
                }

                // The analytics report replaces its skeleton once it's loaded (F-0202).
                if (script && await page.Locator("section.analytics.loading").CountAsync() > 0)
                {
                    await Assertions.Expect(page.Locator("section.analytics.loading")).ToHaveCountAsync(0);
                }

                // The editor's live preview fills in after a request: wait for it.
                if (script && await page.Locator(".md-prev").CountAsync() > 0)
                {
                    await Assertions.Expect(page.Locator(".md-prev > *").First).ToBeVisibleAsync();
                }

                var file = Path.Combine(OutputDirectory, $"{target.Name}-{width}-{label}.png");
                await page.ScreenshotAsync(new() { Path = file, FullPage = true });
                await Assert.That(File.Exists(file)).IsTrue();
            }
        }
    }

}
