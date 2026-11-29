using System.Security.Cryptography;
using System.Text;
using Azure.Storage.Blobs;
using Azure.Storage.Queues;
using Weesite.Content.Sources;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// <c>seed &lt;directory&gt;</c> (T-0128) as the seed workflow runs it against test, here against
/// Azurite: the upload, the version marker and the re-index request (T-0218). The command reads
/// its connections from the command line, as the workflow passes them.
/// </summary>
internal sealed class SeedCommandTests
{
    private const string Post = "posts/hello.md";
    private const string Page = "pages/about.md";
    private const string Image = "c0f10a37852f-gradient.jpg";
    private const string Drawing = "0e3d1bf78702-diagram.svg";

    [Test]
    [Category("containers")]
    public async Task A_first_seed_uploads_the_directory_bumps_the_version_and_asks_for_a_reembed()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var account = await Account.CreateAsync(azurite.GetConnectionString());
        using var seed = SeedDirectory.Create();

        var exit = await account.SeedAsync(seed.Path);

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(await account.TextAsync(ContentContainers.Content, Post)).IsEqualTo(SeedDirectory.PostText);
        await Assert.That(await account.TextAsync(ContentContainers.Content, Page)).IsEqualTo(SeedDirectory.PageText);
        await Assert.That(await account.TextAsync(ContentContainers.Settings, ContentContainers.SiteSettingsFile)).IsEqualTo(SeedDirectory.SettingsText);

        // Each blob carries the hash of the file it was written from, so the next run can tell.
        var metadata = (await account.Blob(ContentContainers.Content, Post).GetPropertiesAsync()).Value.Metadata;
        await Assert.That(metadata[ContentSeeder.SeedHashKey]).IsEqualTo(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(SeedDirectory.PostText))));

        // Images go through the image processor, as uploads do; other media are stored as they are.
        var media = await new BlobMediaStore(account.Blobs).ListAsync(CancellationToken.None);
        await Assert.That(media).Contains(Image);
        await Assert.That(media).Contains(Drawing);
        await Assert.That(media).Contains("c0f10a37852f-gradient-480w.webp");

        // A file beside the top-level directories, such as seed/README.md, belongs to no container.
        await Assert.That(await account.AllBlobsAsync()).DoesNotContainKey("README.md");

        await Assert.That(await new BlobContentStore(account.Blobs).ReadVersionAsync(CancellationToken.None)).IsNotNull();
        var messages = await account.MessagesAsync();
        await Assert.That(messages.Count).IsEqualTo(1);
        await Assert.That(messages[0]).Contains("\"requestedBy\":\"seed workflow\"");
    }

    [Test]
    [Category("containers")]
    public async Task Seeding_again_writes_nothing_unchanged_but_bumps_the_version_and_asks_again()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var account = await Account.CreateAsync(azurite.GetConnectionString());
        using var seed = SeedDirectory.Create();
        await account.SeedAsync(seed.Path);
        var store = new BlobContentStore(account.Blobs);
        var before = await account.AllBlobsAsync();
        var version = await store.ReadVersionAsync(CancellationToken.None);

        var exit = await account.SeedAsync(seed.Path);

        await Assert.That(exit).IsEqualTo(0);
        var after = await account.AllBlobsAsync();
        var marker = $"{ContentContainers.Settings}/{ContentContainers.VersionFile}";
        await Assert.That(after.Where(b => b.Key != marker)).IsEquivalentTo(before.Where(b => b.Key != marker));
        await Assert.That(await store.ReadVersionAsync(CancellationToken.None)).IsNotEqualTo(version);
        await Assert.That((await account.MessagesAsync()).Count).IsEqualTo(2);
    }

    [Test]
    [Category("containers")]
    public async Task A_file_changed_in_the_editor_is_kept_and_a_changed_seed_file_is_written()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var account = await Account.CreateAsync(azurite.GetConnectionString());
        using var seed = SeedDirectory.Create();
        await account.SeedAsync(seed.Path);

        // Saved as the editor saves: through the store, at the version it read.
        var store = new BlobContentStore(account.Blobs);
        var post = await store.ReadAsync(Post, CancellationToken.None);
        const string Edited = "---\ntitle: Hello\n---\nEdited in the editor.\n";
        await Assert.That(await store.WriteAsync(Post, Edited, post!.ETag, CancellationToken.None)).IsNotNull();
        var settings = await store.ReadSettingsFileAsync(ContentContainers.SiteSettingsFile, CancellationToken.None);
        const string EditedSettings = "{ \"name\": \"Renamed in the admin\" }\n";
        await Assert.That(await store.WriteSettingsFileAsync(ContentContainers.SiteSettingsFile, EditedSettings, settings!.ETag, CancellationToken.None)).IsNotNull();

        // The seed changes too: the edited files and one nobody edited.
        const string NewSeed = "---\ntitle: Changed in the seed\n---\nNew text.\n";
        seed.Write("content/" + Post, NewSeed);
        seed.Write("settings/" + ContentContainers.SiteSettingsFile, "{ \"name\": \"Changed in the seed\" }\n");
        seed.Write("content/" + Page, NewSeed);

        var exit = await account.SeedAsync(seed.Path);

        await Assert.That(exit).IsEqualTo(0);
        await Assert.That(await account.TextAsync(ContentContainers.Content, Post)).IsEqualTo(Edited);
        await Assert.That(await account.TextAsync(ContentContainers.Settings, ContentContainers.SiteSettingsFile)).IsEqualTo(EditedSettings);
        await Assert.That(await account.TextAsync(ContentContainers.Content, Page)).IsEqualTo(NewSeed);
    }

    [Test]
    [Category("containers")]
    public async Task A_file_saved_in_the_editor_as_the_seed_has_it_is_the_seeds_again()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var account = await Account.CreateAsync(azurite.GetConnectionString());
        using var seed = SeedDirectory.Create();
        await account.SeedAsync(seed.Path);

        // An editor's save drops the seed's hash; this one keeps the seed's text.
        var store = new BlobContentStore(account.Blobs);
        var post = await store.ReadAsync(Post, CancellationToken.None);
        await store.WriteAsync(Post, SeedDirectory.PostText, post!.ETag, CancellationToken.None);
        await account.SeedAsync(seed.Path);
        var marked = (await account.Blob(ContentContainers.Content, Post).GetPropertiesAsync()).Value.Metadata;
        const string NewSeed = "---\ntitle: Changed in the seed\n---\nNew text.\n";
        seed.Write("content/" + Post, NewSeed);

        await account.SeedAsync(seed.Path);

        await Assert.That(marked).ContainsKey(ContentSeeder.SeedHashKey);
        await Assert.That(await account.TextAsync(ContentContainers.Content, Post)).IsEqualTo(NewSeed);
    }

    [Test]
    public async Task A_missing_directory_exits_with_2_before_touching_storage()
    {
        // The command checks the directory before it reaches for storage: none is needed here.
        var missing = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "weesite-seed-missing-" + Guid.NewGuid().ToString("N"));

        var exit = await SeedCommand.RunAsync(missing, ["--ConnectionStrings:blobs=UseDevelopmentStorage=true", "--ConnectionStrings:queues=UseDevelopmentStorage=true"]);

        await Assert.That(exit).IsEqualTo(2);
    }

    // A storage account in Azurite, with the re-index queue infra creates (infra/app seed.tf).
    private sealed class Account(string connection)
    {
        public BlobServiceClient Blobs { get; } = new(connection);

        private QueueClient Queue { get; } = new QueueServiceClient(connection).GetQueueClient(QueueReindexRequests.QueueName);

        public static async Task<Account> CreateAsync(string connection)
        {
            var account = new Account(connection);
            await account.Queue.CreateAsync();
            return account;
        }

        public Task<int> SeedAsync(string directory) =>
            SeedCommand.RunAsync(directory, [$"--ConnectionStrings:blobs={connection}", $"--ConnectionStrings:queues={connection}"]);

        public BlobClient Blob(string container, string name) => Blobs.GetBlobContainerClient(container).GetBlobClient(name);

        public async Task<string> TextAsync(string container, string name) =>
            (await Blob(container, name).DownloadContentAsync()).Value.Content.ToString();

        // Every blob, as container/name, with its ETag: a blob written again gets a new one.
        public async Task<Dictionary<string, string>> AllBlobsAsync()
        {
            var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
            await foreach (var container in Blobs.GetBlobContainersAsync())
            {
                await foreach (var blob in Blobs.GetBlobContainerClient(container.Name).GetBlobsAsync())
                {
                    blobs[$"{container.Name}/{blob.Name}"] = blob.Properties.ETag.ToString()!;
                }
            }

            return blobs;
        }

        public async Task<List<string>> MessagesAsync() =>
            [.. (await Queue.PeekMessagesAsync(32)).Value.Select(m => m.Body.ToString())];
    }

    // A small seed directory, laid out as the repository's seed/.
    private sealed class SeedDirectory(DirectoryInfo directory) : IDisposable
    {
        public const string PostText = "---\ntitle: Hello\ndate: 2026-01-01\n---\nThe first post.\n";
        public const string PageText = "---\ntitle: About\n---\nAbout this site.\n";
        public const string SettingsText = "{ \"name\": \"Seeded Site\" }\n";

        public string Path => directory.FullName;

        public static SeedDirectory Create()
        {
            var seed = new SeedDirectory(Directory.CreateTempSubdirectory("weesite-seed-"));
            seed.Write("README.md", "Not uploaded.\n");
            seed.Write("content/" + Post, PostText);
            seed.Write("content/" + Page, PageText);
            seed.Write("settings/" + ContentContainers.SiteSettingsFile, SettingsText);
            foreach (var name in new[] { Image, Drawing })
            {
                var target = System.IO.Path.Combine(seed.Path, ContentContainers.Media, name);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
                File.Copy(System.IO.Path.Combine(RepoPaths.Seed, ContentContainers.Media, name), target);
            }

            return seed;
        }

        public void Write(string relative, string text)
        {
            var file = System.IO.Path.Combine(Path, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
        }

        public void Dispose() => directory.Delete(recursive: true);
    }
}
