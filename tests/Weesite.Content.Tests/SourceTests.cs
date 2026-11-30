using Azure;
using Azure.Storage.Blobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Content.Sources;
using Weesite.Tests;

namespace Weesite.Content.Tests;

/// <summary>The repo's seed/ through both sources: the directory, and Azurite after seeding.</summary>
internal sealed class SourceTests
{
    private static readonly string SeedPath = Weesite.Tests.RepoPaths.Seed;

    [Test]
    public async Task A_save_from_files_is_loaded_once_not_again_at_the_next_check()
    {
        // T-0208: the files' reader always said version null, and a save recorded the writer's
        // version, so every check after a save loaded everything again.
        var services = new ServiceCollection().AddLogging()
            .AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddContentFromFiles(SeedPath);
        await using var provider = services.BuildServiceProvider();
        var reloader = provider.GetRequiredService<ContentReloader>();
        await provider.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);
        await reloader.CheckAsync(CancellationToken.None);

        await reloader.ReloadAfterWriteAsync(provider.GetRequiredService<IContentStore>());

        await Assert.That(await reloader.CheckAsync(CancellationToken.None)).IsFalse();
        await Assert.That(provider.GetRequiredService<IContentSource>()).IsSameReferenceAs(provider.GetRequiredService<IContentStore>());
    }

    [Test]
    public async Task File_source_reads_the_sample_site()
    {
        var source = new FileContentStore(SeedPath);

        var files = await source.ReadContentAsync(CancellationToken.None);
        var settings = await source.ReadSettingsAsync(CancellationToken.None);

        await Assert.That(files.Select(f => f.Path)).Contains("posts/hello-world.md");
        await Assert.That(SiteSettings.Parse(settings!).Name).IsEqualTo("Example Site");
        // When each file was last written (F-0342).
        await Assert.That(files.Single(f => f.Path == "pages/about.md").SavedAt)
            .IsEqualTo(new DateTimeOffset(File.GetLastWriteTimeUtc(Path.Combine(SeedPath, "content", "pages", "about.md"))));
    }

    [Test]
    public async Task File_source_reads_only_item_files()
    {
        // T-0201: a .md file outside posts/ and pages/ isn't an item, and loaded as one.
        var root = Directory.CreateTempSubdirectory("weesite-source-").FullName;
        try
        {
            foreach (var path in new[] { "posts/a.md", "pages/b.MD", "posts/2026/c.md", "notes/d.md", "README.md", "posts/e.txt" })
            {
                var file = Path.Combine(root, "content", path);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, "---\ntitle: x\n---\n");
            }

            var files = await new FileContentStore(root).ReadContentAsync(CancellationToken.None);

            await Assert.That(files.Select(f => f.Path)).IsEquivalentTo(["pages/b.MD", "posts/2026/c.md", "posts/a.md"]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Sample_site_builds_without_problems()
    {
        var source = new FileContentStore(SeedPath);
        var site = SiteSettings.Parse((await source.ReadSettingsAsync(CancellationToken.None))!);
        var files = await source.ReadContentAsync(CancellationToken.None);

        var catalog = ContentCatalog.Build(site, files.Select(f => ContentParser.Parse(f.Path, f.Text)));

        await Assert.That(catalog.Problems).IsEmpty();
        var postFiles = Directory.GetFiles(Path.Combine(SeedPath, "content", "posts"), "*.md").Length;
        await Assert.That(catalog.Posts.Count + catalog.Unpublished.Count).IsEqualTo(postFiles);
        await Assert.That(catalog.Unpublished.Select(i => i.Slug)).IsEquivalentTo([
            "a-post-from-the-future", "notes-for-a-future-post", "allee-des-philosophes-at-chantilly",
            "red-anchors-at-chacachacare", "a-keyboard-for-writing-prose", "a-1952-hudson-hornet-in-quebec-city", "a-long-draft-of-walks-and-scripts",
        ]);
        await Assert.That(catalog.NextPublishAt).IsEqualTo(DateTimeOffset.Parse("2099-01-01T08:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        await Assert.That(catalog.FindPage("about")).IsNotNull();
        await Assert.That(site.FindAuthor("example-author")?.Name).IsEqualTo("Example Author");
    }

    [Test]
    [Category("containers")]
    public async Task Blob_source_reads_what_the_seeder_uploaded()
    {
        await using var azurite = await TestAzurite.StartAsync();
        var blobs = new BlobServiceClient(azurite.GetConnectionString());

        await new ContentSeeder(blobs, NullLogger<ContentSeeder>.Instance).SeedAsync(SeedPath, CancellationToken.None);
        // Markdown that isn't an item is left out (T-0201).
        var content = blobs.GetBlobContainerClient(ContentContainers.Content);
        await content.UploadBlobAsync("notes/stray.md", BinaryData.FromString("---\ntitle: Stray\n---\n"));
        await content.UploadBlobAsync("README.md", BinaryData.FromString("# Not an item\n"));
        var source = new BlobContentStore(blobs);
        var files = await source.ReadContentAsync(CancellationToken.None);
        var settings = await source.ReadSettingsAsync(CancellationToken.None);

        // Each file says when its blob was last written (F-0342).
        var about = await content.GetBlobClient("pages/about.md").GetPropertiesAsync();
        await Assert.That(files.Single(f => f.Path == "pages/about.md").SavedAt).IsEqualTo(about.Value.LastModified);
        var expected = Directory.EnumerateFiles(Path.Combine(SeedPath, "content"), "*.md", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(Path.Combine(SeedPath, "content"), f).Replace('\\', '/'));
        await Assert.That(files.Select(f => f.Path)).IsEquivalentTo(expected);
        await Assert.That(SiteSettings.Parse(settings!).Name).IsEqualTo("Example Site");

        // Seeding processed the photo: its WebP variants are stored beside it.
        var media = await new BlobMediaStore(blobs).ListAsync(CancellationToken.None);
        await Assert.That(media).Contains("c0f10a37852f-gradient-480w.webp");
        await Assert.That(media).Contains("c0f10a37852f-gradient-1600w.webp");

        // Seeding again leaves the stored images alone: their names carry their hash (F-0033).
        var image = blobs.GetBlobContainerClient("media").GetBlobClient("c0f10a37852f-gradient.jpg");
        var before = (await image.GetPropertiesAsync()).Value.ETag;
        await new ContentSeeder(blobs, NullLogger<ContentSeeder>.Instance).SeedAsync(SeedPath, CancellationToken.None);
        await Assert.That((await image.GetPropertiesAsync()).Value.ETag).IsEqualTo(before);
    }

    [Test]
    [Category("containers")]
    public async Task Image_sizes_are_kept_with_the_images_so_a_load_needn_t_read_them()
    {
        // F-0107: each start downloaded every original image to measure it.
        await using var azurite = await TestAzurite.StartAsync();
        var blobs = new BlobServiceClient(azurite.GetConnectionString());
        await new ContentSeeder(blobs, NullLogger<ContentSeeder>.Instance).SeedAsync(SeedPath, CancellationToken.None);
        IMediaStore store = new BlobMediaStore(blobs);
        const string Name = "c0f10a37852f-gradient.jpg";
        var data = await File.ReadAllBytesAsync(Path.Combine(SeedPath, "media", Name));
        var size = Media.ImageProcessor.Measure(data);
        var services = new ServiceCollection().AddSingleton(blobs).AddLogging()
            .AddSingleton<Microsoft.Extensions.Configuration.IConfiguration>(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        services.AddContentFromBlobs();
        await using var provider = services.BuildServiceProvider();

        // Seeded images are stored as uploads are, with their size (T-0205); one written to the
        // container some other way, without it, gets it from the first load.
        var seeded = (await store.ListWithSizesAsync(CancellationToken.None)).Single(f => f.Name == Name);
        await blobs.GetBlobContainerClient(ContentContainers.Media).GetBlobClient("456789abcdef-bare.jpg").UploadAsync(new BinaryData(data));
        var bare = (await store.ListWithSizesAsync(CancellationToken.None)).Single(f => f.Name == "456789abcdef-bare.jpg");
        await provider.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);
        var loaded = (await store.ListWithSizesAsync(CancellationToken.None)).Single(f => f.Name == "456789abcdef-bare.jpg");
        await store.WriteAsync("0123456789ab-copy.jpg", data, CancellationToken.None);
        var uploaded = (await store.ListWithSizesAsync(CancellationToken.None)).Single(f => f.Name == "0123456789ab-copy.jpg");
        var variant = (await store.ListWithSizesAsync(CancellationToken.None)).Single(f => f.Name == "c0f10a37852f-gradient-480w.webp");

        await Assert.That(seeded.Size).IsEqualTo(size);
        await Assert.That(bare.Size).IsNull();
        await Assert.That(loaded.Size).IsEqualTo(size);
        await Assert.That(uploaded.Size).IsEqualTo(size);
        await Assert.That(variant.Size).IsNull();
    }

    [Test]
    [Category("containers")]
    public async Task Seeding_again_writes_only_changed_files_and_keeps_edits()
    {
        await using var azurite = await TestAzurite.StartAsync();
        var blobs = new BlobServiceClient(azurite.GetConnectionString());
        var seed = Directory.CreateTempSubdirectory("weesite-seed-");
        try
        {
            Directory.CreateDirectory(Path.Combine(seed.FullName, "content", "posts"));
            var untouched = Path.Combine(seed.FullName, "content", "posts", "untouched.md");
            var changed = Path.Combine(seed.FullName, "content", "posts", "changed.md");
            var edited = Path.Combine(seed.FullName, "content", "posts", "edited.md");
            foreach (var file in new[] { untouched, changed, edited })
            {
                await File.WriteAllTextAsync(file, "first\n");
            }

            var seeder = new ContentSeeder(blobs, NullLogger<ContentSeeder>.Instance);
            var content = blobs.GetBlobContainerClient("content");
            await seeder.SeedAsync(seed.FullName, CancellationToken.None);
            async Task<ETag> Tag(string name) => (await content.GetBlobClient(name).GetPropertiesAsync()).Value.ETag;
            var untouchedBefore = await Tag("posts/untouched.md");
            await content.GetBlobClient("posts/edited.md").UploadAsync(BinaryData.FromString("edited in the editor\n"), overwrite: true);
            await File.WriteAllTextAsync(changed, "second\n");
            await File.WriteAllTextAsync(edited, "second\n");

            await seeder.SeedAsync(seed.FullName, CancellationToken.None);

            async Task<string> Text(string name) => (await content.GetBlobClient(name).DownloadContentAsync()).Value.Content.ToString();
            await Assert.That(await Tag("posts/untouched.md")).IsEqualTo(untouchedBefore);
            await Assert.That(await Text("posts/changed.md")).IsEqualTo("second\n");
            await Assert.That(await Text("posts/edited.md")).IsEqualTo("edited in the editor\n");
        }
        finally
        {
            seed.Delete(recursive: true);
        }
    }

}
