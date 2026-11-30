using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Content.Sources;
using Weesite.Web.Admin;
using Weesite.Web.Seo;

namespace Weesite.Web.Tests;

/// <summary>Scheduled posts become published when their time comes (T-0147).</summary>
internal sealed class ScheduledPublishingTests
{
    private const string Due = "---\ntitle: Due now\nslug: due-now\ndate: 2026-01-01\nstatus: scheduled\npublish_at: 2026-01-01T08:00:00Z\n---\n\nIts time has come.\n";

    [Test]
    public async Task A_due_item_is_published_audited_and_sent_and_a_future_one_waits()
    {
        using var copy = Copy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = Configured(site);
        var publisher = factory.Services.GetRequiredService<ScheduledPublishing>();
        var queue = factory.Services.GetRequiredService<IndexNowQueue>();

        var published = await publisher.PublishDueAsync(CancellationToken.None);
        var text = await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "due-now.md"));
        var future = await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "a-post-from-the-future.md"));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(published).IsEqualTo(1);
        // Published is the default, which the editor leaves out.
        await Assert.That(text).DoesNotContain("status:");
        await Assert.That(text).DoesNotContain("publish_at");
        await Assert.That(future).Contains("status: scheduled");
        await Assert.That(audit.Select(e => $"{e.Actor} {e.Action} {e.Target}")).IsEquivalentTo(["schedule status-published posts/due-now.md"]);
        await Assert.That(queue.Reader.TryRead(out var sent)).IsTrue();
        await Assert.That(sent!.Url).IsEqualTo("https://example.org/blog/due-now");
        await Assert.That(await publisher.PublishDueAsync(CancellationToken.None)).IsEqualTo(0);
    }

    [Test]
    public async Task A_due_item_with_pending_changes_is_published_and_its_changes_still_wait()
    {
        // ADR 0013: a due item is public, so its edits wait; publishing it changes only its status,
        // so the changes can still be published after.
        using var copy = Copy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = Configured(site);
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/due-now.md", CancellationToken.None))!;
        var saved = (Weesite.Content.ContentSaved)await editor.SaveAsync("posts/due-now.md", opened.Draft with { Title = "Due now, changed" }, opened.ETag, 1, null, Weesite.Content.SaveMode.Pending, CancellationToken.None);

        var published = await factory.Services.GetRequiredService<ScheduledPublishing>().PublishDueAsync(CancellationToken.None);
        var text = await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "due-now.md"));
        var changes = await editor.PublishChangesAsync("posts/due-now.md", saved.ETag, null, CancellationToken.None);

        await Assert.That(saved.Pending).IsTrue();
        await Assert.That(published).IsEqualTo(1);
        await Assert.That(text).DoesNotContain("status:");
        await Assert.That(text).Contains("title: Due now\n");
        await Assert.That(changes).IsTypeOf<Weesite.Content.ContentSaved>();
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "due-now.md"))).Contains("Due now, changed");
    }

    [Test]
    public async Task Changes_whose_time_has_come_are_published_and_audited()
    {
        // T-0235: a published item's changes scheduled for a time go public then.
        using var copy = Copy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = Configured(site);
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        var saved = (Weesite.Content.ContentSaved)await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Title = "Hello, on time" }, opened.ETag, 1, null, Weesite.Content.SaveMode.Pending, CancellationToken.None);
        var scheduled = (Weesite.Content.ContentSaved)await editor.ScheduleChangesAsync("posts/hello-world.md", saved.ETag, DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        var publisher = factory.Services.GetRequiredService<ScheduledPublishing>();
        var waiting = await publisher.PublishDueAsync(CancellationToken.None);

        // Its time comes: the stored copy says so, as it will an hour from now.
        var pending = Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md");
        var text = await File.ReadAllTextAsync(pending);
        await File.WriteAllTextAsync(pending, System.Text.RegularExpressions.Regex.Replace(text, "publish_at: [^\n]+", "publish_at: 2026-01-01T08:00:00Z", System.Text.RegularExpressions.RegexOptions.NonBacktracking));
        await factory.Services.GetRequiredService<Weesite.Content.ContentLoader>().LoadAsync(CancellationToken.None);
        var published = await publisher.PublishDueAsync(CancellationToken.None);
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(scheduled.Pending).IsTrue();
        await Assert.That(waiting).IsEqualTo(1);
        await Assert.That(published).IsEqualTo(1);
        await Assert.That(File.Exists(pending)).IsFalse();
        var item = await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "hello-world.md"));
        await Assert.That(item).Contains("Hello, on time");
        await Assert.That(item).DoesNotContain("status:");
        await Assert.That(audit.Select(e => $"{e.Actor} {e.Action} {e.Target}")).Contains("schedule changes-published posts/hello-world.md");
    }

    [Test]
    public async Task Changes_another_replica_has_just_published_arent_audited_as_published_again()
    {
        // F-0322: between this replica's read and its publish, another one wrote the changes over
        // the public copy; the copy, from an import, has no base to check. Unchanged isn't published.
        using var copy = Copy();
        await using var site = new SiteFactory(copy.Root);
        PublishingMeanwhile? store = null;
        await using var factory = Configured(site).WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            var existing = services.Last(d => d.ServiceType == typeof(IContentStore));
            services.Remove(existing);
            services.AddSingleton<IContentStore>(provider => store = new PublishingMeanwhile((IContentStore)(existing.ImplementationInstance ?? existing.ImplementationFactory!(provider))));
        }));
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        var pending = Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md");
        Directory.CreateDirectory(Path.GetDirectoryName(pending)!);
        await File.WriteAllTextAsync(pending, (opened.Draft with { Title = "Hello, on time", Status = Weesite.Content.ContentStatus.Scheduled, PublishAt = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero) }).ToMarkdown());
        File.Delete(Path.Combine(copy.Root, "content", "posts", "due-now.md"));
        await factory.Services.GetRequiredService<Weesite.Content.ContentLoader>().LoadAsync(CancellationToken.None);
        store!.Arm("posts/hello-world.md");

        var published = await factory.Services.GetRequiredService<ScheduledPublishing>().PublishDueAsync(CancellationToken.None);
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(store.Published).IsTrue();
        await Assert.That(published).IsEqualTo(0);
        await Assert.That(audit.Select(e => e.Action)).DoesNotContain("changes-published");
        await Assert.That(File.Exists(pending)).IsFalse();
    }

    [Test]
    public async Task Two_at_once_publish_it_once()
    {
        // Two replicas noticing the same item: the version check lets one save.
        using var copy = Copy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = Configured(site);
        var publisher = factory.Services.GetRequiredService<ScheduledPublishing>();

        var counts = await Task.WhenAll(publisher.PublishDueAsync(CancellationToken.None), publisher.PublishDueAsync(CancellationToken.None));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(counts.Sum()).IsEqualTo(1);
        await Assert.That(audit.Count(e => e.Action == "status-published")).IsEqualTo(1);
    }

    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public async Task A_refused_item_isnt_read_again_until_the_content_changes()
    {
        // F-0226: a due post the editor refuses (its summary is too long to save) is said once, and
        // not read from storage on every tick after that: its file is made unreadable, which a read
        // would fail on.
        using var copy = Copy();
        var refusedFile = Path.Combine(copy.Root, "content", "posts", "too-long.md");
        await File.WriteAllTextAsync(refusedFile, $"---\ntitle: Too long\nslug: too-long\ndate: 2026-01-01\nstatus: scheduled\npublish_at: 2026-01-01T08:00:00Z\nsummary: {new string('x', 400)}\n---\n\nText.\n");
        await using var site = new SiteFactory(copy.Root);
        await using var factory = Configured(site);
        var publisher = factory.Services.GetRequiredService<ScheduledPublishing>();

        // The first pass publishes due-now, and its save reloads the content, so the second reads
        // the refused post once more; from then on the content stays the same.
        var first = await publisher.PublishDueAsync(CancellationToken.None);
        var second = await publisher.PublishDueAsync(CancellationToken.None);
        File.SetUnixFileMode(refusedFile, UnixFileMode.None);
        try
        {
            var third = await publisher.PublishDueAsync(CancellationToken.None);

            await Assert.That(first).IsEqualTo(1);
            await Assert.That(second).IsEqualTo(0);
            await Assert.That(third).IsEqualTo(0);
        }
        finally
        {
            File.SetUnixFileMode(refusedFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    // The content store, with another replica that publishes an item's pending changes once armed:
    // at the second read of the item, between this replica's look at the changes and its publish.
    private sealed class PublishingMeanwhile(IContentStore inner) : IContentStore
    {
        private string? _armed;
        private int _reads;

        public bool Published { get; private set; }

        public void Arm(string path) => (_armed, _reads) = (path, 0);

        public async Task<StoredFile?> ReadAsync(string path, CancellationToken cancellationToken)
        {
            if (path == _armed && ++_reads == 2
                && await inner.ReadAsync(path, cancellationToken) is { } item
                && await inner.ReadAsync(Weesite.Content.ContentPaths.PendingOf(path), cancellationToken) is { } pending
                && Weesite.Content.ContentDraft.Read(path, pending.Text).Item is { } changes)
            {
                var text = (Weesite.Content.ContentDraft.From(changes) with { Status = Weesite.Content.ContentStatus.Published, PublishAt = null }).ToMarkdown();
                Published = await inner.WriteAsync(path, text, item.ETag, cancellationToken) is not null;
            }

            return await inner.ReadAsync(path, cancellationToken);
        }

        public Task<string?> WriteAsync(string path, string text, string? ifMatch, CancellationToken cancellationToken) => inner.WriteAsync(path, text, ifMatch, cancellationToken);

        public Task<string?> WriteAsync(string path, string text, string? ifMatch, string? basedOn, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, text, ifMatch, basedOn, cancellationToken);

        public Task<string?> BumpVersionAsync(CancellationToken cancellationToken) => inner.BumpVersionAsync(cancellationToken);

        public Task<IReadOnlyList<Revision>> ListRevisionsAsync(string path, CancellationToken cancellationToken) => inner.ListRevisionsAsync(path, cancellationToken);

        public Task<string?> ReadRevisionAsync(string path, string versionId, CancellationToken cancellationToken) => inner.ReadRevisionAsync(path, versionId, cancellationToken);

        public Task<bool> DeleteAsync(string path, string ifMatch, CancellationToken cancellationToken) => inner.DeleteAsync(path, ifMatch, cancellationToken);

        public Task<StoredFile?> ReadSettingsFileAsync(string name, CancellationToken cancellationToken) => inner.ReadSettingsFileAsync(name, cancellationToken);

        public Task<string?> WriteSettingsFileAsync(string name, string text, string? ifMatch, CancellationToken cancellationToken) =>
            inner.WriteSettingsFileAsync(name, text, ifMatch, cancellationToken);
    }

    // The sample site with a post whose time has come, and IndexNow on.
    private static SiteCopy Copy()
    {
        var copy = new SiteCopy();
        File.WriteAllText(Path.Combine(copy.Root, "content", "posts", "due-now.md"), Due);
        var file = Path.Combine(copy.Root, "settings", "site.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json["indexNow"] = new JsonObject { ["enabled"] = true, ["key"] = "indexnow-0123456789abcdef0123456789abcdef" };
        File.WriteAllText(file, json.ToJsonString());
        return copy;
    }

    // No timer (the test calls it), Site:BaseUrl for addresses outside a request, and IndexNow
    // holding what it would send.
    private static WebApplicationFactory<Program> Configured(SiteFactory site) =>
        site.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Content:ReloadSeconds", "0");
            builder.UseSetting("Site:BaseUrl", "https://example.org");
            builder.UseSetting("IndexNow:BatchSeconds", "3600");
        });
}
