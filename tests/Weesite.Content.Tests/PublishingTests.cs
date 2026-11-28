using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Weesite.Content.Sources;

namespace Weesite.Content.Tests;

/// <summary>Drafts, scheduled items and reloading (ADR 0005).</summary>
internal sealed class PublishingTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-09T12:00:00Z", CultureInfo.InvariantCulture);

    private static string Post(string slug, string extra = "", string date = "2026-01-01") =>
        $"---\ntitle: {slug}\nslug: {slug}\ndate: {date}\n{extra}---\nBody of {slug}.\n";

    private static ParseResult Parse(string slug, string extra = "") => ContentParser.Parse($"posts/{slug}.md", Post(slug, extra));

    [Test]
    [Arguments("", ContentStatus.Published)]
    [Arguments("status: published\n", ContentStatus.Published)]
    [Arguments("status: draft\n", ContentStatus.Draft)]
    [Arguments("status: scheduled\npublish_at: 2026-11-10T09:00:00Z\n", ContentStatus.Scheduled)]
    [Arguments("status: scheduled\npublish_at: 2026-11-10T09:00:00+01:00\n", ContentStatus.Scheduled)]
    [Arguments("status: scheduled\npublish_at: 2026-11-10T09:00:00z\n", ContentStatus.Scheduled)]
    public async Task Status_comes_from_front_matter(string extra, ContentStatus status) =>
        await Assert.That(Parse("a", extra).Item?.Status).IsEqualTo(status);

    [Test]
    [Arguments("status: secret\n", "The status must be published, draft, scheduled or archived")]
    [Arguments("status: scheduled\n", "A scheduled item needs a publish time (publish_at).")]
    [Arguments("status: scheduled\npublish_at: 2026-11-10T09:00:00\n", "isn't a time with an offset")]
    [Arguments("status: scheduled\npublish_at: tomorrow\n", "isn't a time with an offset")]
    public async Task Invalid_status_or_publish_time_is_reported(string extra, string message) =>
        await Assert.That(Parse("a", extra).Error).Contains(message);

    [Test]
    [Arguments("kind: note\n", ContentField.Kind)]
    [Arguments("title: \"\"\n", ContentField.Title)]
    [Arguments("updated: soon\n", ContentField.Updated)]
    [Arguments("tags: [A b]\n", ContentField.Tags)]
    [Arguments("redirect_from: [Old One]\n", ContentField.RedirectFrom)]
    [Arguments("status: secret\n", ContentField.Status)]
    [Arguments("status: scheduled\n", ContentField.PublishAt)]
    [Arguments("status: scheduled\npublish_at: tomorrow\n", ContentField.PublishAt)]
    public async Task A_parse_error_names_its_field(string extra, ContentField field)
    {
        // T-0209: the editor marks the field it's given, not one guessed from the message.
        var result = Parse("a", extra);

        await Assert.That(result).IsTypeOf<ParseFailure>();
        await Assert.That(((ParseFailure)result).Field).IsEqualTo(field);
    }

    [Test]
    [Arguments("2026-11-10T09:00:00Z", true)]
    [Arguments("2026-11-10T09:00:00z", true)]
    [Arguments(" 2026-11-10T09:00:00+01:00 ", true)]
    [Arguments("2026-11-10T09:00:00-05:00", true)]
    [Arguments("2026-11-10T09:00:00", false)]
    [Arguments("2026-11-10", false)]
    [Arguments("tomorrow", false)]
    [Arguments("", false)]
    [Arguments(null, false)]
    public async Task A_publish_time_needs_an_explicit_offset(string? text, bool valid)
    {
        // F-0276: the front matter and the editor tools read publish times the same way.
        await Assert.That(ContentParser.TryParsePublishAt(text, out _)).IsEqualTo(valid);
    }

    [Test]
    public async Task Only_published_and_due_items_are_public()
    {
        var catalog = ContentCatalog.Build(SiteSettings.Empty,
        [
            Parse("live", "tags: [x]\n"),
            Parse("draft", "tags: [x]\nstatus: draft\nredirect_from: [old-draft]\n"),
            Parse("due", "status: scheduled\npublish_at: 2026-11-09T11:00:00Z\n"),
            Parse("later", "status: scheduled\npublish_at: 2026-11-09T13:00:00Z\n"),
            Parse("much-later", "status: scheduled\npublish_at: 2026-12-01T00:00:00Z\n"),
        ], now: Now);

        await Assert.That(catalog.Posts.Select(p => p.Slug)).IsEquivalentTo(["live", "due"]);
        await Assert.That(catalog.Unpublished.Select(p => p.Slug)).IsEquivalentTo(["draft", "later", "much-later"]);
        await Assert.That(catalog.FindPost("draft")).IsNull();
        await Assert.That(catalog.FindPostRedirect("old-draft")).IsNull();
        await Assert.That(catalog.Tags["x"].Select(p => p.Slug)).IsEquivalentTo(["live"]);
        await Assert.That(catalog.NextPublishAt).IsEqualTo(DateTimeOffset.Parse("2026-11-09T13:00:00Z", CultureInfo.InvariantCulture));
    }

    [Test]
    public async Task A_draft_cannot_take_a_published_items_slug()
    {
        var catalog = ContentCatalog.Build(SiteSettings.Empty,
        [
            ContentParser.Parse("posts/a.md", Post("same")),
            ContentParser.Parse("posts/b.md", Post("same", "status: draft\n")),
        ], now: Now);

        await Assert.That(catalog.Posts.Count).IsEqualTo(1);
        await Assert.That(catalog.Problems).Contains(p => p.Contains("'same' is already used", StringComparison.Ordinal));
    }

    [Test]
    [Arguments("draft")]
    [Arguments("scheduled\npublish_at: 2026-12-01T00:00:00Z")]
    [Arguments("archived")]
    public async Task A_published_item_keeps_its_slug_over_one_whose_file_sorts_first(string status)
    {
        // F-0247: the first file by name won, and a draft could take a published post off the site.
        var catalog = ContentCatalog.Build(SiteSettings.Empty,
        [
            ContentParser.Parse("posts/aa-notes.md", Post("launch", $"status: {status}\n")),
            ContentParser.Parse("posts/zz-launch.md", Post("launch")),
        ], now: Now);

        await Assert.That(catalog.FindPost("launch")?.SourcePath).IsEqualTo("posts/zz-launch.md");
        await Assert.That(catalog.Problems.Single()).IsEqualTo("posts/aa-notes.md: slug 'launch' is already used by posts/zz-launch.md");
    }

    [Test]
    public async Task Overlapping_loads_end_with_the_newest_content()
    {
        var source = new FakeSource();
        source.Files.Add(new SourceFile("posts/a.md", Post("a")));
        using var app = Services(source, new Clock(Now));
        var loader = app.GetRequiredService<ContentLoader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();
        var gate = new TaskCompletionSource();
        source.Gate = gate.Task;

        // A slow load reads the old files, then a save adds one and loads again (F-0042).
        var slow = loader.LoadAsync(CancellationToken.None);
        await source.Reached.Task;
        source.Files.Add(new SourceFile("posts/b.md", Post("b")));
        var fresh = loader.LoadAsync(CancellationToken.None);
        gate.SetResult();
        await Task.WhenAll(slow, fresh);

        await Assert.That(content.Current.Posts.Select(p => p.Slug)).IsEquivalentTo(["a", "b"]);
    }

    [Test]
    public async Task Reloader_reloads_when_the_version_changes()
    {
        var source = new FakeSource { Version = "1" };
        source.Files.Add(new SourceFile("posts/a.md", Post("a")));
        using var app = Services(source, new Clock(Now));
        var reloader = app.GetRequiredService<ContentReloader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();
        await app.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);

        var first = await reloader.CheckAsync(CancellationToken.None);
        source.Files.Add(new SourceFile("posts/b.md", Post("b")));
        var unchanged = await reloader.CheckAsync(CancellationToken.None);
        source.Version = "2";
        var changed = await reloader.CheckAsync(CancellationToken.None);

        await Assert.That(first).IsFalse();
        await Assert.That(unchanged).IsFalse();
        await Assert.That(changed).IsTrue();
        await Assert.That(content.Current.Posts.Select(p => p.Slug)).IsEquivalentTo(["a", "b"]);
    }

    [Test]
    public async Task A_save_during_the_startup_load_is_loaded_by_the_first_check()
    {
        // F-0247: the first check took the marker bumped during the load as the one loaded, and the
        // replica served a catalog without that save until the next one.
        var source = new FakeSource { Version = "1" };
        source.Files.Add(new SourceFile("posts/a.md", Post("a")));
        var gate = new TaskCompletionSource();
        source.Gate = gate.Task;
        await using var app = Services(source, new Clock(Now));
        var reloader = app.GetRequiredService<ContentReloader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();

        var load = app.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);
        await source.Reached.Task;
        source.Files.Add(new SourceFile("posts/b.md", Post("b")));
        source.Version = "2";
        gate.SetResult();
        await load;
        var missing = content.Current.FindPost("b");
        var reloaded = await reloader.CheckAsync(CancellationToken.None);

        await Assert.That(missing).IsNull();
        await Assert.That(reloaded).IsTrue();
        await Assert.That(content.Current.FindPost("b")).IsNotNull();
        await Assert.That(await reloader.CheckAsync(CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task Reloader_publishes_scheduled_items_when_they_come_due()
    {
        var source = new FakeSource();
        source.Files.Add(new SourceFile("posts/soon.md", Post("soon", "status: scheduled\npublish_at: 2026-11-09T12:05:00Z\n")));
        var clock = new Clock(Now);
        using var app = Services(source, clock);
        var reloader = app.GetRequiredService<ContentReloader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();
        await app.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);

        var early = await reloader.CheckAsync(CancellationToken.None);
        clock.Now = Now.AddMinutes(6);
        var due = await reloader.CheckAsync(CancellationToken.None);

        await Assert.That(early).IsFalse();
        await Assert.That(due).IsTrue();
        await Assert.That(content.Current.FindPost("soon")).IsNotNull();
        await Assert.That(content.Current.NextPublishAt).IsNull();
    }

    [Test]
    public async Task A_reload_that_failed_is_tried_again()
    {
        // F-0108: the new version was recorded before the load, so a failed load was never retried.
        var source = new FakeSource { Version = "1" };
        source.Files.Add(new SourceFile("posts/a.md", Post("a")));
        var clock = new Clock(Now);
        await using var app = Services(source, clock);
        var reloader = app.GetRequiredService<ContentReloader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();
        await app.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);
        await reloader.CheckAsync(CancellationToken.None);

        source.Files.Add(new SourceFile("posts/b.md", Post("b")));
        source.Version = "2";
        source.FailNext = true;
        await Assert.That(async () => await reloader.CheckAsync(CancellationToken.None)).Throws<InvalidOperationException>();
        var retried = await reloader.CheckAsync(CancellationToken.None);

        await Assert.That(retried).IsTrue();
        await Assert.That(content.Current.FindPost("b")).IsNotNull();
    }

    [Test]
    public async Task Settings_that_cannot_be_read_keep_the_last_ones_and_the_content_loads()
    {
        // F-0108: a site.json of the wrong types threw from every load, startup included.
        var source = new FakeSource { Version = "1", Settings = """{"name": "First"}""" };
        source.Files.Add(new SourceFile("posts/a.md", Post("a")));
        source.Files.Add(new SourceFile("posts/b.md", Post("b", "tags: [x, ~]\n")));
        await using var app = Services(source, new Clock(Now));
        var loader = app.GetRequiredService<ContentLoader>();
        var content = app.GetRequiredService<ContentCatalogProvider>();
        await loader.LoadAsync(CancellationToken.None);

        source.Settings = """{"name": 5}""";
        await loader.LoadAsync(CancellationToken.None);

        await Assert.That(content.Current.Site.Name).IsEqualTo("First");
        await Assert.That(content.Current.FindPost("a")).IsNotNull();
        await Assert.That(content.Current.Problems.Single()).Contains("posts/b.md");
    }

    private static ServiceProvider Services(FakeSource source, Clock clock)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<TimeProvider>(clock);
        services.AddContentFromFiles(Path.GetTempPath());
        services.Replace(ServiceDescriptor.Singleton<IContentSource>(source));
        return services.BuildServiceProvider();
    }

    private sealed class FakeSource : IContentSource
    {
        public List<SourceFile> Files { get; } = [];

        public string? Version { get; set; }

        // Set to hold the next read after it has taken its snapshot, until the task completes.
        public Task? Gate { get; set; }

        public TaskCompletionSource Reached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Settings { get; set; }

        // Set to make the next content read fail, once.
        public bool FailNext { get; set; }

        public async Task<IReadOnlyList<SourceFile>> ReadContentAsync(CancellationToken cancellationToken)
        {
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("Storage is unreachable.");
            }

            IReadOnlyList<SourceFile> snapshot = [.. Files];
            if (Gate is { } gate)
            {
                Gate = null;
                Reached.TrySetResult();
                await gate;
            }

            return snapshot;
        }

        public Task<string?> ReadSettingsAsync(CancellationToken cancellationToken) => Task.FromResult(Settings);

        public Task<string?> ReadVersionAsync(CancellationToken cancellationToken) => Task.FromResult(Version);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
