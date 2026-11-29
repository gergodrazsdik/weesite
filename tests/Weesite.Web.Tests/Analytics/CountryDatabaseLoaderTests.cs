using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Web.Analytics;

namespace Weesite.Web.Tests;

/// <summary>
/// The country database's loader when the database is missing, corrupt or out of reach (T-0218):
/// it never throws, keeps the database in use, says what's wrong, and looks again every hour
/// while there's none.
/// </summary>
internal sealed class CountryDatabaseLoaderTests
{
    private const string Missing = "there's no country database yet";
    private const string Failed = "the country database couldn't be loaded";
    private static readonly TimeSpan Enough = TimeSpan.FromSeconds(10);

    [Test]
    public async Task A_missing_file_records_no_countries_and_says_so_once()
    {
        using var folder = new Folder();
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), file: folder.Path("none.mmdb"));

        await loader.Run.RefreshAsync(CancellationToken.None);
        await loader.Run.RefreshAsync(CancellationToken.None);

        await Assert.That(loader.Lookup.Version).IsNull();
        await Assert.That(loader.Lookup.Find("203.0.113.7")).IsNull();
        await Assert.That(loader.Lines.Count(l => l.Contains(Missing, StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task A_corrupt_file_is_logged_and_a_good_one_after_it_loads()
    {
        using var folder = new Folder();
        var path = folder.Path("country.mmdb");
        await File.WriteAllBytesAsync(path, new byte[4096]);
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), file: path);

        await loader.Run.RefreshAsync(CancellationToken.None);
        var corrupt = loader.Lookup.Version;
        Database("NL").Save(path);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        await loader.Run.RefreshAsync(CancellationToken.None);

        await Assert.That(corrupt).IsNull();
        await Assert.That(loader.Lines.Single(l => l.Contains(Failed, StringComparison.Ordinal))).Contains("Warning").And.Contains("InvalidDataException");
        await Assert.That(loader.Lookup.Find("203.0.113.7")).IsEqualTo("NL");
    }

    [Test]
    public async Task A_corrupt_file_over_a_good_one_leaves_the_good_one_in_use()
    {
        using var folder = new Folder();
        var path = folder.Path("country.mmdb");
        Database("NL").Save(path);
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), file: path);
        await loader.Run.RefreshAsync(CancellationToken.None);
        var good = loader.Lookup.Version;

        // Cut short, as a copy interrupted halfway leaves it; then removed.
        var bytes = await File.ReadAllBytesAsync(path);
        await File.WriteAllBytesAsync(path, bytes[..(bytes.Length / 2)]);
        await loader.Run.RefreshAsync(CancellationToken.None);
        var afterCorrupt = (loader.Lookup.Version, loader.Lookup.Find("203.0.113.7"));
        File.Delete(path);
        await loader.Run.RefreshAsync(CancellationToken.None);

        await Assert.That(good).IsNotNull();
        await Assert.That(afterCorrupt).IsEqualTo((good, "NL"));
        await Assert.That(loader.Lookup.Version).IsEqualTo(good);
        await Assert.That(loader.Lines.Count(l => l.Contains(Failed, StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(loader.Lines.Count(l => l.Contains(Missing, StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task Unreachable_storage_is_logged_and_never_thrown_but_a_cancel_is()
    {
        // Nothing listens on the discard port: every request fails at once, without retries.
        var blobs = new BlobServiceClient(
            new Uri("http://127.0.0.1:9/devstoreaccount1"),
            new BlobClientOptions { Retry = { MaxRetries = 0, NetworkTimeout = TimeSpan.FromSeconds(5) } });
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), blobs: blobs);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await loader.Run.RefreshAsync(CancellationToken.None);

        await Assert.That(loader.Lookup.Version).IsNull();
        await Assert.That(loader.Lines.Single(l => l.Contains(Failed, StringComparison.Ordinal))).Contains("Warning");
        await Assert.That(async () => await loader.Run.RefreshAsync(cancelled.Token)).Throws<OperationCanceledException>();
    }

    [Test]
    [Category("containers")]
    public async Task The_blob_loads_once_per_version_and_a_corrupt_upload_leaves_the_one_in_use()
    {
        await using var azurite = TestAzurite.Create();
        await azurite.StartWithRetryAsync();
        var blobs = new BlobServiceClient(azurite.GetConnectionString());
        var blob = blobs.GetBlobContainerClient(CountryDatabaseLoader.Container).GetBlobClient(CountryDatabaseLoader.BlobName);
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), blobs: blobs);

        // No container yet, as on a site without the geoip workflow.
        await loader.Run.RefreshAsync(CancellationToken.None);
        await loader.Run.RefreshAsync(CancellationToken.None);
        var missing = loader.Lookup.Version;

        await blobs.GetBlobContainerClient(CountryDatabaseLoader.Container).CreateAsync();
        var uploaded = await blob.UploadAsync(BinaryData.FromBytes(Database("NL").ToBytes()), new BlobUploadOptions { Metadata = new Dictionary<string, string> { ["month"] = "2026-11" } });
        await loader.Run.RefreshAsync(CancellationToken.None);
        await loader.Run.RefreshAsync(CancellationToken.None);
        var loaded = loader.Lookup.Version;

        await blob.UploadAsync(BinaryData.FromBytes(new byte[4096]), overwrite: true);
        await loader.Run.RefreshAsync(CancellationToken.None);

        await Assert.That(missing).IsNull();
        await Assert.That(loader.Lines.Count(l => l.Contains(Missing, StringComparison.Ordinal))).IsEqualTo(1);
        await Assert.That(loaded).IsEqualTo(uploaded.Value.ETag.ToString());
        await Assert.That(loader.Lines.Single(l => l.Contains("Visitor countries: loaded", StringComparison.Ordinal))).Contains("month 2026-11");
        await Assert.That(loader.Lookup.Version).IsEqualTo(loaded);
        await Assert.That(loader.Lookup.Find("203.0.113.7")).IsEqualTo("NL");
        await Assert.That(loader.Lines.Count(l => l.Contains(Failed, StringComparison.Ordinal))).IsEqualTo(1);
    }

    [Test]
    public async Task Without_a_database_it_looks_again_every_hour_and_then_once_a_day()
    {
        using var folder = new Folder();
        var path = folder.Path("country.mmdb");
        var clock = new WaitingClock();
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), file: path, clock: clock);
        await loader.Run.StartAsync(CancellationToken.None);

        // Missing: it waits an hour.
        await clock.Waiting.WaitAsync(Enough);
        Database("NL").Save(path);
        clock.Fake.Advance(TimeSpan.FromMinutes(59));
        var beforeTheHour = loader.Lookup.Version;
        clock.Fake.Advance(TimeSpan.FromMinutes(1));
        await clock.Waiting.WaitAsync(Enough);
        var afterTheHour = loader.Lookup.Find("203.0.113.7");

        // Loaded: it waits a day.
        Database("BE").Save(path);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        clock.Fake.Advance(TimeSpan.FromHours(23));
        var beforeTheDay = loader.Lookup.Find("203.0.113.7");
        clock.Fake.Advance(TimeSpan.FromHours(1));
        await clock.Waiting.WaitAsync(Enough);

        await loader.Run.StopAsync(CancellationToken.None);
        await Assert.That(beforeTheHour).IsNull();
        await Assert.That(afterTheHour).IsEqualTo("NL");
        await Assert.That(beforeTheDay).IsEqualTo("NL");
        await Assert.That(loader.Lookup.Find("203.0.113.7")).IsEqualTo("BE");
    }

    [Test]
    public async Task With_analytics_off_it_loads_nothing()
    {
        using var folder = new Folder();
        var path = folder.Path("country.mmdb");
        Database("NL").Save(path);
        using var loader = new Loader(new CountryLookup(NullLogger<CountryLookup>.Instance), file: path, enabled: false);

        await loader.Run.StartAsync(CancellationToken.None);
        await loader.Run.ExecuteTask!.WaitAsync(Enough);

        await Assert.That(loader.Lookup.Version).IsNull();
    }

    private static MmdbWriter Database(string country) => new MmdbWriter().Add("203.0.113.0/24", country);

    // A loader with its lookup, its log lines and what it reads: a file, or else the Blob service.
    private sealed class Loader : IDisposable
    {
        private readonly LogLines _log = new();
        private readonly ILoggerFactory _logs;
        private readonly ServiceProvider _services;

        public Loader(CountryLookup lookup, string? file = null, BlobServiceClient? blobs = null, TimeProvider? clock = null, bool enabled = true)
        {
            Lookup = lookup;
            _logs = LoggerFactory.Create(b => b.AddProvider(_log));
            var settings = new Dictionary<string, string?> { ["Analytics:Enabled"] = enabled ? "true" : "false", ["Analytics:CountryDatabase"] = file };
            var services = new ServiceCollection();
            if (blobs is not null)
            {
                services.AddSingleton(blobs);
            }

            _services = services.BuildServiceProvider();
            Run = new CountryDatabaseLoader(lookup, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), _services, clock ?? TimeProvider.System, _logs.CreateLogger<CountryDatabaseLoader>());
        }

        public CountryLookup Lookup { get; }

        public CountryDatabaseLoader Run { get; }

        public IEnumerable<string> Lines => _log.Lines;

        public void Dispose()
        {
            Run.Dispose();
            _services.Dispose();
            _logs.Dispose();
            _log.Dispose();
        }
    }

    private sealed class Folder : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory("weesite-geoip-").FullName;

        public string Path(string name) => System.IO.Path.Combine(_root, name);

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
