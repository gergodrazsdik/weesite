using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content.Media;

namespace Weesite.Content.Tests;

/// <summary>Uploads: checks, names, processing (brief, Images and attachments).</summary>
internal sealed class MediaLibraryTests
{
    [Test]
    public async Task The_file_store_opens_nothing_beside_its_folder()
    {
        // T-0122: "media2" starts with "media" too; the check needs the separator.
        var parent = Directory.CreateTempSubdirectory("weesite-media-");
        try
        {
            Directory.CreateDirectory(Path.Combine(parent.FullName, "media"));
            Directory.CreateDirectory(Path.Combine(parent.FullName, "media2"));
            await File.WriteAllTextAsync(Path.Combine(parent.FullName, "media2", "secret.txt"), "x");
            await File.WriteAllTextAsync(Path.Combine(parent.FullName, "media", "ok.txt"), "x");
            var store = new Weesite.Content.Sources.FileMediaStore(Path.Combine(parent.FullName, "media"));

            var outside = await store.OpenAsync("../media2/secret.txt", CancellationToken.None);
            var inside = await store.OpenAsync("ok.txt", CancellationToken.None);

            await Assert.That(outside).IsNull();
            await Assert.That(inside).IsNotNull();
            await inside!.Content.DisposeAsync();
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    private static readonly string SeedMedia = Path.Combine(Weesite.Tests.RepoPaths.Seed, "media");

    [Test]
    public async Task An_image_is_stored_under_its_hash_with_its_variants_and_indexed()
    {
        using var site = new Site();
        var photo = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "c0f10a37852f-gradient.jpg"));

        var outcome = await site.Library.UploadAsync("My Photo.JPEG", photo, CancellationToken.None);

        var item = ((MediaUploaded)outcome).Item;
        await Assert.That(item.Name).Matches("^[0-9a-f]{12}-my-photo\\.jpg$");
        await Assert.That(item.Path).IsEqualTo("/media/" + item.Name);
        await Assert.That((item.Width, item.Height)).IsEqualTo((1800, 1200));
        await Assert.That(File.Exists(Path.Combine(site.Root, "media", item.Name.Replace(".jpg", "-960w.webp", StringComparison.Ordinal)))).IsTrue();
        await Assert.That(site.Catalog.Media.Find(item.Name)).IsNotNull();
    }

    [Test]
    public async Task A_webp_named_like_a_variant_is_listed_as_an_image()
    {
        // F-0247: hero-1920w.webp was taken for a generated variant and left out of Media.
        using var site = new Site();
        using var image = NetVips.Image.NewFromBuffer(await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "b368a21f9e93-sample.png")));

        var outcome = await site.Library.UploadAsync("hero-1920w.webp", image.WebpsaveBuffer(), CancellationToken.None);

        var item = ((MediaUploaded)outcome).Item;
        await Assert.That(item.Name).EndsWith("-hero-1920-w.webp");
        await Assert.That(MediaIndex.IsVariant(item.Name)).IsFalse();
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Single().Name).IsEqualTo(item.Name);
        await Assert.That(site.Catalog.Media.Find(item.Name)).IsNotNull();
    }

    [Test]
    public async Task An_images_description_is_kept_with_it_until_it_is_deleted()
    {
        // F-0139: the alt text given at upload comes back when the image is listed again.
        using var site = new Site();
        var png = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "b368a21f9e93-sample.png"));

        var uploaded = ((MediaUploaded)await site.Library.UploadAsync("a.png", png, CancellationToken.None, "  A blue square, árvíztűrő  ")).Item;
        await Assert.That(uploaded.Alt).IsEqualTo("A blue square, árvíztűrő");
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Single().Alt).IsEqualTo("A blue square, árvíztűrő");

        // Uploaded again without one, it keeps it; with a new one, it takes that.
        await Assert.That(((MediaUploaded)await site.Library.UploadAsync("a.png", png, CancellationToken.None)).Item.Alt).IsEqualTo("A blue square, árvíztűrő");
        await site.Library.UploadAsync("a.png", png, CancellationToken.None, "A small blue square");
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Single().Alt).IsEqualTo("A small blue square");

        // Archiving keeps it; deleting the file forgets it.
        await site.Library.SetArchivedAsync(uploaded.Name, true, CancellationToken.None);
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Single() is { IsArchived: true, Alt: "A small blue square" }).IsTrue();
        await site.Library.DeleteAsync(uploaded.Name, CancellationToken.None);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(site.Root, "settings", "media.json"))).DoesNotContain("descriptions");
    }

    [Test]
    public async Task An_image_is_stored_variants_first_and_original_last()
    {
        // T-0205: uploads, the import and the seeder store images this one way (F-0033, T-0122).
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "c0f10a37852f-gradient.jpg"));
        var store = new RecordingStore();

        var written = await MediaLibrary.StoreAsync(store, "c0f10a37852f-gradient.jpg", jpeg, CancellationToken.None);
        var notes = await MediaLibrary.StoreAsync(store, "abcdef012345-notes.txt", "hello"u8.ToArray(), CancellationToken.None);

        await Assert.That(written).IsEqualTo(store.Writes.Count - 1);
        await Assert.That(written).IsGreaterThan(1);
        await Assert.That(store.Writes[..^2].All(MediaIndex.IsVariant)).IsTrue();
        await Assert.That(store.Writes[^2]).IsEqualTo("c0f10a37852f-gradient.jpg");
        await Assert.That(notes).IsEqualTo(1);
        await Assert.That(store.Writes[^1]).IsEqualTo("abcdef012345-notes.txt");
    }

    [Test]
    [Arguments("a.png", null, true)]
    [Arguments("a.jpg", "  ", true)]
    [Arguments("a.png", "A blue square", false)]
    [Arguments("notes.txt", null, false)]
    public async Task Every_image_needs_a_description(string fileName, string? alt, bool refused) =>
        await Assert.That(MediaLibrary.NeedsDescription(fileName, alt)).IsEqualTo(refused);

    [Test]
    [Arguments("{\"archived\": [\"a.png\"], \"descriptions\": {\"a.png\": \"A blue")]
    [Arguments("[\"a.png\"]")]
    [Arguments("{\"archived\": \"a.png\"}")]
    public async Task Unreadable_media_settings_are_never_written_over(string stored)
    {
        // F-0270: read as empty and written back, every description and archived name was lost.
        using var site = new Site();
        var file = Path.Combine(site.Root, "settings", "media.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, stored);

        var archived = await site.Library.SetArchivedAsync("b.png", true, CancellationToken.None);
        var described = await site.Library.SetDescriptionAsync("b.png", "A red square", CancellationToken.None);

        await Assert.That(archived).IsEqualTo(SettingsSaveResult.Unreadable);
        await Assert.That(described).IsEqualTo(SettingsSaveResult.Unreadable);
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(stored);
    }

    [Test]
    public async Task Media_settings_say_whether_a_change_changed_anything()
    {
        using var site = new Site();

        await Assert.That(await site.Library.SetArchivedAsync("b.png", true, CancellationToken.None)).IsEqualTo(SettingsSaveResult.Saved);
        await Assert.That(await site.Library.SetArchivedAsync("b.png", true, CancellationToken.None)).IsEqualTo(SettingsSaveResult.Unchanged);
        await Assert.That(await site.Library.SetDescriptionAsync("b.png", "A red square", CancellationToken.None)).IsEqualTo(SettingsSaveResult.Saved);
        await Assert.That(await site.Library.SetDescriptionAsync("b.png", " A red square ", CancellationToken.None)).IsEqualTo(SettingsSaveResult.Unchanged);
    }

    [Test]
    public async Task An_image_named_as_another_kind_is_refused()
    {
        // T-0122: libvips picks its decoder from the content, so the name must match it.
        using var site = new Site();
        var jpeg = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "c0f10a37852f-gradient.jpg"));

        var outcome = await site.Library.UploadAsync("photo.png", jpeg, CancellationToken.None);

        await Assert.That(((MediaRejected)outcome).Reason).Contains("isn't a PNG image");
    }

    [Test]
    public async Task An_authors_upload_keeps_the_stored_description()
    {
        // T-0122: the description is shared; an author's upload of the same image doesn't change it.
        using var site = new Site();
        var png = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "b368a21f9e93-sample.png"));
        await site.Library.UploadAsync("a.png", png, CancellationToken.None, "A blue square");

        var again = ((MediaUploaded)await site.Library.UploadAsync("a.png", png, CancellationToken.None, "Something else", replaceDescription: false)).Item;

        await Assert.That(again.Alt).IsEqualTo("A blue square");
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Single().Alt).IsEqualTo("A blue square");
    }

    [Test]
    public async Task Attachments_keep_no_description()
    {
        using var site = new Site();

        var item = ((MediaUploaded)await site.Library.UploadAsync("notes.txt", "hello"u8.ToArray(), CancellationToken.None, "ignored")).Item;

        await Assert.That(item.Alt).IsNull();
        await Assert.That(File.Exists(Path.Combine(site.Root, "settings", "media.json"))).IsFalse();
    }

    [Test]
    public async Task The_same_file_twice_is_stored_once()
    {
        using var site = new Site();
        var png = await File.ReadAllBytesAsync(Path.Combine(SeedMedia, "b368a21f9e93-sample.png"));

        var first = (MediaUploaded)await site.Library.UploadAsync("a.png", png, CancellationToken.None);
        var second = (MediaUploaded)await site.Library.UploadAsync("a.png", png, CancellationToken.None);

        await Assert.That(second.Item.Name).IsEqualTo(first.Item.Name);
        await Assert.That((await site.Library.ListAsync(CancellationToken.None)).Count).IsEqualTo(1);
    }

    [Test]
    [Arguments("tool.exe", "MZ", ".exe files aren't accepted")]
    [Arguments("fake.png", "not an image", "isn't a readable image")]
    [Arguments("drawing.png", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"/>", "isn't a PNG image")]
    [Arguments("paper.pdf", "<html>", "isn't a PDF")]
    [Arguments("drawing.svg", "<html><script>alert(1)</script>", "isn't an SVG image")]
    [Arguments("archive.zip", "hello", "isn't a ZIP archive")]
    [Arguments("notes.txt", "a\0b", "isn't plain text")]
    [Arguments("empty.txt", "", "between 1 byte")]
    [Arguments("data.json", "{\n  \"a\": 1,\n}", "isn't valid JSON (line 3)")]
    [Arguments("config.yaml", "a: 1\nb: [2, 3\n", "isn't valid YAML (line")]
    [Arguments("config.yml", "a: 1\n\tb: 2\n", "isn't valid YAML (line")]
    [Arguments("install.sh", "echo hi", ".sh files aren't accepted")]
    [Arguments("app.js", "alert(1)", ".js files aren't accepted")]
    public async Task Files_whose_contents_dont_match_are_refused(string name, string contents, string reason)
    {
        using var site = new Site();

        var outcome = await site.Library.UploadAsync(name, System.Text.Encoding.UTF8.GetBytes(contents), CancellationToken.None);

        await Assert.That(((MediaRejected)outcome).Reason).Contains(reason);
        await Assert.That(await site.Library.ListAsync(CancellationToken.None)).IsEmpty();
    }

    [Test]
    [Arguments("data.json", "{\"a\": 1}")]
    [Arguments("config.yaml", "a: 1\n")]
    public async Task Data_files_with_a_byte_order_mark_are_stored(string name, string contents)
    {
        // F-0220: Notepad and Windows PowerShell 5 start UTF-8 files with a byte order mark.
        using var site = new Site();

        var outcome = await site.Library.UploadAsync(name, [.. System.Text.Encoding.UTF8.Preamble, .. System.Text.Encoding.UTF8.GetBytes(contents)], CancellationToken.None);

        await Assert.That(outcome).IsTypeOf<MediaUploaded>();
    }

    [Test]
    public async Task Attachments_that_match_their_type_are_stored()
    {
        using var site = new Site();

        var pdf = await site.Library.UploadAsync("Report 2026.pdf", "%PDF-1.7\n..."u8.ToArray(), CancellationToken.None);
        var svg = await site.Library.UploadAsync("diagram.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\"/>"u8.ToArray(), CancellationToken.None);

        await Assert.That(((MediaUploaded)pdf).Item.Name).EndsWith("-report-2026.pdf");
        await Assert.That(((MediaUploaded)svg).Item.IsImage).IsFalse();
    }

    [Test]
    [Arguments("settings.json", "settings.json", "{\"name\": \"Example\", \"tags\": [\"a\", \"b\"]}")]
    [Arguments("workflow.yaml", "workflow.yaml", "on:\n  push:\n    branches: [main]\n")]
    [Arguments("compose.yml", "compose.yml", "services:\n  web:\n    image: example\n")]
    [Arguments("Cargo.toml", "cargo.toml", "[package]\nname = \"example\"\n")]
    public async Task Data_files_that_parse_are_stored_as_attachments(string name, string stored, string contents)
    {
        using var site = new Site();

        var outcome = await site.Library.UploadAsync(name, System.Text.Encoding.UTF8.GetBytes(contents), CancellationToken.None);

        var item = ((MediaUploaded)outcome).Item;
        await Assert.That(item.Name).EndsWith("-" + stored);
        await Assert.That(item.IsImage).IsFalse();
    }

    [Test]
    [Arguments("Árvíztűrő Tükör.JPEG", "arvizturo-tukor.jpg")]
    [Arguments("../../etc/passwd.txt", "passwd.txt")]
    [Arguments("???.png", "file.png")]
    [Arguments("a  b__c.PNG", "a-b-c.png")]
    [Arguments("hero-1920w.webp", "hero-1920-w.webp")]
    [Arguments("480W.WEBP", "480-w.webp")]
    [Arguments("hero-1920w.jpg", "hero-1920w.jpg")]
    [Arguments("draw.webp", "draw.webp")]
    [Arguments("a-w.webp", "a-w.webp")]
    public async Task Names_are_made_safe(string uploaded, string safe) =>
        await Assert.That(MediaLibrary.SafeName(uploaded)).IsEqualTo(safe);

    [Test]
    public async Task Saving_refuses_images_without_alt_text()
    {
        using var site = new Site();
        var editor = site.Services.GetRequiredService<ContentEditor>();
        var draft = new ContentDraft { Title = "Pics", Slug = "pics", Date = new DateOnly(2026, 11, 9), Status = ContentStatus.Draft, Body = "![](/media/x.png)" };

        var outcome = await editor.SaveAsync(null, draft, null, CancellationToken.None);

        await Assert.That(((ContentInvalid)outcome).Message).Contains("needs a description");
    }


    // A site in a temporary directory.
    private sealed class Site : IDisposable
    {
        public Site()
        {
            Root = Directory.CreateTempSubdirectory("weesite-media-").FullName;
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
            services.AddContentFromFiles(Root);
            Services = services.BuildServiceProvider();
            Services.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
        }

        public string Root { get; }

        public ServiceProvider Services { get; }

        public MediaLibrary Library => Services.GetRequiredService<MediaLibrary>();

        public ContentCatalog Catalog => Services.GetRequiredService<ContentCatalogProvider>().Current;

        public void Dispose()
        {
            Services.Dispose();
            Directory.Delete(Root, recursive: true);
        }
    }

    // Records the order of writes; nothing else is called.
    private sealed class RecordingStore : Weesite.Content.Sources.IMediaStore
    {
        public List<string> Writes { get; } = [];

        public Task WriteAsync(string name, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            Writes.Add(name);
            return Task.CompletedTask;
        }

        public Task<Weesite.Content.Sources.MediaFile?> OpenAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
