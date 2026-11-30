namespace Weesite.Web.Tests;

/// <summary>The home page's banner image, written as post images are (F-0340).</summary>
internal sealed class HomeBannerTests
{
    private const string Ferry = "0b5389dec5f5-ferry.jpg";

    [Test]
    public async Task A_banner_with_copies_gets_a_srcset_sizes_and_its_size()
    {
        using var copy = Copy(["0b5389dec5f5-ferry-480w.webp", "0b5389dec5f5-ferry-960w.webp"]);
        await using var site = new SiteFactory(copy.Root);
        using var client = site.CreateClient();

        var home = await client.GetStringAsync(new Uri("/", UriKind.Relative));

        await Assert.That(home).Contains(
            "<img class=\"banner\" src=\"/media/0b5389dec5f5-ferry.jpg\""
            + " srcset=\"/media/0b5389dec5f5-ferry-480w.webp 480w, /media/0b5389dec5f5-ferry-960w.webp 960w, /media/0b5389dec5f5-ferry.jpg 1200w\""
            + " sizes=\"(min-width: 67.5rem) 64.5rem, calc(100vw - 3rem)\" width=\"1200\" height=\"1001\" alt fetchpriority=\"high\" />");

        // In the HTML at high priority, it needs no preload, which would fetch the original.
        await Assert.That(home).DoesNotContain("<link rel=\"preload\" as=\"image\"");
    }

    [Test]
    public async Task A_banner_without_copies_stays_as_it_was()
    {
        using var copy = Copy([]);
        await using var site = new SiteFactory(copy.Root);
        using var client = site.CreateClient();

        var home = await client.GetStringAsync(new Uri("/", UriKind.Relative));

        await Assert.That(home).Contains("<img class=\"banner\" src=\"/media/0b5389dec5f5-ferry.jpg\" alt fetchpriority=\"high\" />");
    }

    // The sample site with the ferry as its banner, and the copies named (their bytes don't matter).
    private static SiteCopy Copy(string[] variants)
    {
        var copy = new SiteCopy();
        var media = Path.Combine(copy.Root, "media");
        Directory.CreateDirectory(media);
        File.Copy(Path.Combine(SiteFactory.SeedPath, "media", Ferry), Path.Combine(media, Ferry));
        foreach (var variant in variants)
        {
            File.WriteAllBytes(Path.Combine(media, variant), [1, 2, 3]);
        }

        var settings = Path.Combine(copy.Root, "settings", "site.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("\"privacyPage\"", $"\"banner\": \"/media/{Ferry}\",\n  \"privacyPage\"", StringComparison.Ordinal));
        return copy;
    }
}
