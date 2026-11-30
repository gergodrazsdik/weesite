using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>Importing a backup zip (T-0051): reviewed first, new files added, overwrites by choice, nothing deleted.</summary>
internal sealed partial class ImportTests
{
    private const string Manifest = """{"format":1,"site":"Other Site","exportedAt":"2026-11-10T09:00:00.0000000+00:00"}""";

    [Test]
    public async Task An_import_adds_new_files_and_overwrites_only_what_is_ticked()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var seedPost = await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "notes-on-static-rendering.md"));
        var siteJson = await File.ReadAllTextAsync(Path.Combine(copy.Root, "settings", "site.json"));
        var zip = Zip(
            ("weesite-backup.json", Manifest),
            ("content/posts/imported-post.md", Post("Imported post", "imported-post")),
            ("content/posts/hello-world.md", Post("Hello again", "hello-world")),
            ("content/posts/notes-on-static-rendering.md", seedPost),
            ("content/posts/taken-address.md", Post("Taken", "notes-on-static-rendering")),
            ("content/posts/broken.md", "no front matter at all"),
            ("content/posts/notes.txt", "not Markdown"),
            ("settings/site.json", siteJson.Replace("Example Site", "Other Site", StringComparison.Ordinal)),
            ("media/0123456789ab-imported.png", Png),
            ("media/abcdef012345-fake.png", "not an image"),
            ("../escape.md", "nope"));

        using var uploaded = await UploadAsync(admin, zip);
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;

        await Assert.That(uploaded.StatusCode).IsEqualTo(HttpStatusCode.Redirect);
        await Assert.That(review).Contains("From Other Site, exported 2026-11-10 09:00:00 UTC.");
        await Assert.That(review).Contains("<div><dt>New</dt><dd>2</dd></div>");
        await Assert.That(review).Contains("<div><dt>In both, different</dt><dd>2</dd></div>");
        await Assert.That(review).Contains("<div><dt>The same</dt><dd>1</dd></div>");
        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>5</dd></div>");
        await Assert.That(review).Contains("media/abcdef012345-fake.png</span>: The file isn't a readable image.");
        await Assert.That(review).Contains("Its address is already used by posts/notes-on-static-rendering.md.");
        await Assert.That(review).Contains("name=\"overwrite\" value=\"settings/site.json|");
        var hello = Overwrite("content/posts/hello-world.md").Match(review).Groups[1].Value;
        await Assert.That(hello).IsNotEmpty();

        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review,
            ("id", id), ("action", "apply"), ("overwrite", hello));
        var result = WebUtility.HtmlDecode(await admin.GetStringAsync(applied.Headers.Location));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(result).Contains("Imported: 2 added, 1 overwritten, 1 kept as they were. 5 couldn't be imported (listed in the review).");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "imported-post.md"))).Contains("Imported post");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "hello-world.md"))).Contains("Hello again");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "settings", "site.json"))).IsEqualTo(siteJson);
        await Assert.That(File.Exists(Path.Combine(copy.Root, "media", "0123456789ab-imported.png"))).IsTrue();
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "posts", "broken.md"))).IsFalse();
        await Assert.That(File.Exists(Path.Combine(copy.Root, "media", "abcdef012345-fake.png"))).IsFalse();
        await Assert.That(await factory.CreateClient().GetStringAsync(new Uri("/blog/imported-post", UriKind.Relative))).Contains("Imported post");
        await Assert.That(audit.Select(e => e.Action)).Contains("backup-imported");
    }

    [Test]
    public async Task A_backup_of_the_site_imports_back_with_every_settings_file()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        await factory.Services.GetRequiredService<Weesite.Content.AuthorProfiles>().SaveAsync(new Weesite.Content.Author { Id = "editor-ada", Name = "Ada Example", Bio = "Writes." }, CancellationToken.None);
        await factory.Services.GetRequiredService<Weesite.Content.Media.MediaLibrary>().SetArchivedAsync("0e3d1bf78702-diagram.svg", archived: true, CancellationToken.None);
        var settings = Path.Combine(copy.Root, "settings");
        var authors = await File.ReadAllTextAsync(Path.Combine(settings, "authors.json"));
        var media = await File.ReadAllTextAsync(Path.Combine(settings, "media.json"));

        using var download = await BackupTests.DownloadAsync(admin);
        var backup = await download.Content.ReadAsByteArrayAsync();
        File.Delete(Path.Combine(settings, "authors.json"));
        File.Delete(Path.Combine(settings, "media.json"));
        using var uploaded = await UploadAsync(admin, backup);
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        // Settings files are imported when ticked, also new ones (T-0177).
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"),
            ("overwrite", "settings/authors.json|"), ("overwrite", "settings/media.json|"));

        await Assert.That(review).Contains("name=\"overwrite\" value=\"settings/authors.json|\"");
        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>0</dd></div>");
        await Assert.That(review).Contains("<div><dt>New</dt><dd>2</dd></div>");
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(settings, "authors.json"))).IsEqualTo(authors);
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(settings, "media.json"))).IsEqualTo(media);
    }

    [Test]
    public async Task A_backup_carries_pending_changes_and_imports_them_back()
    {
        // ADR 0013: a published item's pending changes are content too.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Title = "Hello, pending" }, opened.ETag, 1, null, Weesite.Content.SaveMode.Pending, CancellationToken.None);
        var pending = Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md");
        var text = await File.ReadAllTextAsync(pending);

        using var download = await BackupTests.DownloadAsync(admin);
        var backup = await download.Content.ReadAsByteArrayAsync();
        File.Delete(pending);
        using var uploaded = await UploadAsync(admin, backup);
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));

        await Assert.That(review).Contains("content/pending/posts/hello-world.md");
        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>0</dd></div>");
        await Assert.That(await File.ReadAllTextAsync(pending)).IsEqualTo(text);
    }

    [Test]
    public async Task Imported_pending_changes_are_based_on_the_public_copy_in_the_backup()
    {
        // F-0322: without a base, publishing them skipped the check, and undid a fix the site
        // published after the backup, which the import kept.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var editor = factory.Services.GetRequiredService<Weesite.Content.ContentEditor>();
        var opened = (await editor.OpenAsync("posts/hello-world.md", CancellationToken.None))!;
        await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Title = "Hello, pending" }, opened.ETag, 1, null, Weesite.Content.SaveMode.Pending, CancellationToken.None);
        using var download = await BackupTests.DownloadAsync(admin);
        var backup = await download.Content.ReadAsByteArrayAsync();
        File.Delete(Path.Combine(copy.Root, "content", "pending", "posts", "hello-world.md"));
        await factory.Services.GetRequiredService<Weesite.Content.ContentLoader>().LoadAsync(CancellationToken.None);
        var fixedPublic = await editor.SaveAsync("posts/hello-world.md", opened.Draft with { Body = "A fix published after the backup." }, opened.ETag, CancellationToken.None);

        using var uploaded = await UploadAsync(admin, backup);
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));
        var changes = (await editor.OpenForEditingAsync("posts/hello-world.md", CancellationToken.None))!;
        var published = await editor.PublishChangesAsync("posts/hello-world.md", changes.ETag, null, CancellationToken.None);

        await Assert.That(fixedPublic).IsTypeOf<Weesite.Content.ContentSaved>();
        await Assert.That(changes.Pending).IsTrue();
        await Assert.That(published).IsEqualTo(new Weesite.Content.ContentConflict(PublicChanged: true));
        await Assert.That(await File.ReadAllTextAsync(Path.Combine(copy.Root, "content", "posts", "hello-world.md"))).Contains("A fix published after the backup.");
    }

    [Test]
    public async Task A_settings_file_of_the_wrong_shape_is_refused()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);

        using var uploaded = await UploadAsync(admin, Zip(("weesite-backup.json", Manifest), ("settings/authors.json", "{}"), ("settings/site.json", "[]")));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));

        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>2</dd></div>");
        await Assert.That(review).Contains("Not the JSON this settings file holds");
    }

    [Test]
    public async Task An_overwrite_leaves_alone_a_file_changed_on_the_site_after_the_review()
    {
        // F-0109: the overwrite took whatever version was there at apply time, losing the edit.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var file = Path.Combine(copy.Root, "content", "posts", "hello-world.md");

        using var uploaded = await UploadAsync(admin, Zip(("weesite-backup.json", Manifest), ("content/posts/hello-world.md", Post("Hello again", "hello-world"))));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        var edited = (await File.ReadAllTextAsync(file)).Replace("title:", "title: Edited meanwhile #", StringComparison.Ordinal);
        await File.WriteAllTextAsync(file, edited);
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review,
            ("id", id), ("action", "apply"), ("overwrite", Overwrite("content/posts/hello-world.md").Match(review).Groups[1].Value));

        await Assert.That(applied.Headers.Location?.OriginalString).Contains("conflicts=1");
        await Assert.That(await File.ReadAllTextAsync(file)).IsEqualTo(edited);
    }

    [Test]
    public async Task Entries_the_site_could_not_use_are_refused_in_the_review()
    {
        // F-0109 and F-0119: settings the loader can't read, a reserved slug, a name twice.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);

        using var uploaded = await UploadAsync(admin, Zip(
            ("weesite-backup.json", Manifest),
            ("settings/site.json", """{"name": 5}"""),
            ("content/pages/blog.md", "---\nkind: page\ntitle: Blog\nslug: blog\n---\nText.\n"),
            ("content/posts/twice.md", Post("Twice", "twice")),
            ("content/posts/twice.md", Post("Twice again", "twice"))));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));

        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>3</dd></div>");
        await Assert.That(review).Contains("Not the JSON this settings file holds");
        await Assert.That(review).Contains("The slug 'blog' is reserved for the site.");
        await Assert.That(review).Contains("It's in the zip more than once.");
    }

    [Test]
    public async Task Files_in_folders_and_large_ones_import_as_the_site_loads_them()
    {
        // F-0119: the site loads posts/2024/x.md and .MD files and the editor saves up to 4 MB,
        // but the import refused them, so a backup of such a site didn't come back whole.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        // T-0122: the longest text a post may have imports; a longer one would be skipped at load.
        var large = Post("Large", "large").Replace("Text of Large.", new string('x', Weesite.Content.ContentDraft.MaxBodyLength - 100), StringComparison.Ordinal);
        var tooLarge = Post("Too large", "too-large").Replace("Text of Too large.", new string('x', 2 * 1024 * 1024), StringComparison.Ordinal);

        using var uploaded = await UploadAsync(admin, Zip(
            ("weesite-backup.json", Manifest),
            ("content/posts/2024/in-a-folder.md", Post("In a folder", "in-a-folder")),
            ("content/posts/shouting.MD", Post("Shouting", "shouting")),
            ("content/posts/large.md", large),
            ("content/posts/too-large.md", tooLarge),
            ("content/posts/../escape.md", Post("Escape", "escape"))));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));

        await Assert.That(review).Contains("<div><dt>New</dt><dd>3</dd></div>");
        await Assert.That(review).Contains("<div><dt>Can't import</dt><dd>2</dd></div>");
        await Assert.That(review).Contains("The text is longer than");
    }

    [Test]
    [Arguments("""{"format": 1.5}""")]
    [Arguments("""{"format": "1"}""")]
    [Arguments("[]")]
    public async Task A_manifest_of_another_shape_is_not_a_backup(string manifest)
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);

        using var uploaded = await UploadAsync(admin, Zip(("weesite-backup.json", manifest), ("content/posts/a.md", Post("A", "a"))));
        using var review = await admin.GetAsync(uploaded.Headers.Location);

        await Assert.That(review.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync())).Contains("That isn't a Weesite backup zip");
    }

    [Test]
    public async Task A_zip_with_too_many_files_is_not_read()
    {
        // T-0122: the count comes from the zip's end record, before its directory is read.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var files = new List<(string, object)> { ("weesite-backup.json", Manifest) };
        files.AddRange(Enumerable.Range(0, SiteImport.MaxEntries).Select(i => ($"content/posts/p{i}.txt", (object)"x")));

        using var uploaded = await UploadAsync(admin, Zip([.. files]));
        using var review = await admin.GetAsync(uploaded.Headers.Location);

        await Assert.That(WebUtility.HtmlDecode(await review.Content.ReadAsStringAsync())).Contains("That isn't a Weesite backup zip");
    }

    [Test]
    public async Task Imported_images_are_processed_and_their_copies_made_again()
    {
        // T-0122: the backup's own copies are left out; the original is processed as an upload is
        // (metadata stripped), and its copies made from it.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var gradient = await File.ReadAllBytesAsync(Path.Combine(SiteFactory.SeedPath, "media", "c0f10a37852f-gradient.jpg"));

        using var uploaded = await UploadAsync(admin, Zip(
            ("weesite-backup.json", Manifest),
            ("media/0123456789ab-imported.jpg", gradient),
            ("media/0123456789ab-imported-480w.webp", "not really an image")));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        await Assert.That(review).DoesNotContain("imported-480w.webp");
        await Assert.That(review).Contains("<div><dt>New</dt><dd>1</dd></div>");
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));

        var media = Path.Combine(copy.Root, "media");
        await Assert.That(File.Exists(Path.Combine(media, "0123456789ab-imported.jpg"))).IsTrue();
        await Assert.That(await File.ReadAllBytesAsync(Path.Combine(media, "0123456789ab-imported-480w.webp"))).IsNotEquivalentTo(System.Text.Encoding.UTF8.GetBytes("not really an image"));
    }

    [Test]
    public async Task An_import_that_stops_partway_is_audited_and_says_what_it_wrote()
    {
        // F-0248: a storage error partway left the files written so far, no audit entry and an
        // error page that said nothing about them.
        const string Broken = "0123456789ab-unwritable.png";
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        var media = new FailingMedia(new Weesite.Content.Sources.FileMediaStore(Path.Combine(copy.Root, "media")), Broken);
        await using var factory = site.WithTestSignIn().WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<Weesite.Content.Sources.IMediaStore>(media)));
        using var admin = Client(factory);

        using var uploaded = await UploadAsync(admin, Zip(
            ("weesite-backup.json", Manifest),
            ("content/posts/imported-post.md", Post("Imported post", "imported-post")),
            ("media/" + Broken, Png)));
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(uploaded.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var applied = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));
        var after = WebUtility.HtmlDecode(await admin.GetStringAsync(new Uri(applied.Headers.Location!.OriginalString, UriKind.Relative)));
        var audit = await factory.Services.GetRequiredService<IAuditLog>().LatestAsync(5, CancellationToken.None);

        await Assert.That(applied.Headers.Location!.OriginalString).IsEqualTo($"/admin/backup?import={id}&stopped=1&added=1&overwritten=0");
        await Assert.That(after).Contains("The import stopped partway: 1 added and 0 overwritten before it stopped");
        await Assert.That(after).Contains("<div><dt>New</dt><dd>1</dd></div>");
        await Assert.That(after).Contains("<div><dt>The same</dt><dd>1</dd></div>");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "posts", "imported-post.md"))).IsTrue();
        await Assert.That(audit.Any(e => e.Action == "backup-imported" && e.Target == "1 added, 0 overwritten, 0 kept, 0 changed meanwhile; failed")).IsTrue();
    }

    [Test]
    public async Task A_zip_that_is_not_a_backup_is_refused_and_a_cancelled_import_is_gone()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);

        using var notBackup = await UploadAsync(admin, Zip(("content/posts/a.md", Post("A", "a"))));
        var refused = WebUtility.HtmlDecode(await admin.GetStringAsync(notBackup.Headers.Location));
        using var backup = await UploadAsync(admin, Zip(("weesite-backup.json", Manifest), ("content/posts/later.md", Post("Later", "later"))));
        var review = await admin.GetStringAsync(backup.Headers.Location);
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        // Cancel comes first (U-01) but belongs to a form of its own: the review's first submit
        // button, the one Enter presses, is Apply.
        var form = review[review.IndexOf("<form class=\"import-review\"", StringComparison.Ordinal)..];
        form = form[..form.IndexOf("</form>", StringComparison.Ordinal)];
        await Assert.That(Regex.Match(form, "<button [^>]*type=\"submit\"(?! form=)[^>]*>").Value).Contains("value=\"apply\"");
        await Assert.That(form.IndexOf("value=\"cancel\"", StringComparison.Ordinal)).IsLessThan(form.IndexOf("value=\"apply\"", StringComparison.Ordinal));
        await Assert.That(review).Contains("form=\"import-cancel\" name=\"action\" value=\"cancel\"");
        await Assert.That(review).Contains($"<form id=\"import-cancel\" method=\"post\" action=\"/admin/backup/import/apply\" hidden>");
        using var cancelled = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "cancel"));
        using var again = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));

        await Assert.That(refused).Contains("That isn't a Weesite backup zip");
        await Assert.That(cancelled.Headers.Location?.OriginalString).IsEqualTo("/admin/backup?importCancelled=1");
        await Assert.That(again.Headers.Location?.OriginalString).Contains("importError=");
        await Assert.That(File.Exists(Path.Combine(copy.Root, "content", "posts", "later.md"))).IsFalse();
    }

    [Test]
    public async Task Uploads_need_the_antiforgery_token_first_and_an_admin()
    {
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        using var author = Client(factory, EditorRole.Author);

        using var file = new ByteArrayContent(Zip(("weesite-backup.json", Manifest)));
        using var noToken = new MultipartFormDataContent();
        noToken.Add(file, "file", "backup.zip");
        using var withoutToken = await admin.PostAsync(new Uri("/admin/backup/import", UriKind.Relative), noToken);
        using var asAuthor = await author.GetAsync(new Uri("/admin/backup", UriKind.Relative));

        await Assert.That(withoutToken.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(asAuthor.Headers.Location?.AbsolutePath).IsEqualTo("/admin/forbidden");
    }

    [Test]
    public async Task Imported_settings_show_what_they_change_and_are_written_only_when_ticked()
    {
        // T-0177: after a reset the site has no site.json, and a backup's used to be written
        // without a tick: now the review shows where contact messages would go first.
        using var copy = new SiteCopy();
        await using var site = new SiteFactory(copy.Root);
        await using var factory = site.WithTestSignIn();
        using var admin = Client(factory);
        var siteJsonPath = Path.Combine(copy.Root, "settings", "site.json");
        var siteJson = await File.ReadAllTextAsync(siteJsonPath);
        var imported = siteJson.Replace("owner@example.com", "someone@elsewhere.example", StringComparison.Ordinal);
        File.Delete(siteJsonPath);
        var zip = Zip(("weesite-backup.json", Manifest), ("settings/site.json", imported));

        using var first = await UploadAsync(admin, zip);
        var review = WebUtility.HtmlDecode(await admin.GetStringAsync(first.Headers.Location));
        var id = Regex.Match(review, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var unticked = await PostFormAsync(admin, "/admin/backup/import/apply", review, ("id", id), ("action", "apply"));
        var afterUnticked = File.Exists(siteJsonPath);

        using var second = await UploadAsync(admin, zip);
        var again = WebUtility.HtmlDecode(await admin.GetStringAsync(second.Headers.Location));
        var secondId = Regex.Match(again, "name=\"id\" value=\"([0-9a-f]{32})\"").Groups[1].Value;
        using var ticked = await PostFormAsync(admin, "/admin/backup/import/apply", again, ("id", secondId), ("action", "apply"), ("overwrite", "settings/site.json|"));

        await Assert.That(review).Contains("Import site.json: the site has none");
        await Assert.That(review).Contains("<th scope=\"row\">Where contact messages go</th>");
        await Assert.That(review).Contains("<td>(not set)</td>");
        await Assert.That(review).Contains("<td>someone@elsewhere.example</td>");
        await Assert.That(afterUnticked).IsFalse();
        await Assert.That(await File.ReadAllTextAsync(siteJsonPath)).IsEqualTo(imported);
    }

    [Test]
    public async Task A_changed_site_json_shows_only_the_settings_it_changes()
    {
        using var copy = new SiteCopy();
        var siteJson = await File.ReadAllTextAsync(Path.Combine(copy.Root, "settings", "site.json"));

        var changes = SettingsReview.Compare(siteJson, siteJson.Replace("owner@example.com", "someone@elsewhere.example", StringComparison.Ordinal));

        await Assert.That(changes).IsEquivalentTo([new SettingChange("ContactRecipient", "owner@example.com", "someone@elsewhere.example")]);
    }

    private static string Post(string title, string slug) =>
        $"---\ntitle: \"{title}\"\nslug: {slug}\ndate: 2026-11-01\n---\n\nText of {title}.\n";

    // The sample image from the seed, under another name.
    private static readonly byte[] Png = File.ReadAllBytes(Path.Combine(SiteFactory.SeedPath, "media", "b368a21f9e93-sample.png"));

    private static byte[] Zip(params (string Name, object Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var stream = zip.CreateEntry(name).Open();
                stream.Write(content as byte[] ?? Encoding.UTF8.GetBytes((string)content));
            }
        }

        return buffer.ToArray();
    }

    // Uploads the way the page's form does: the antiforgery token first, then the file.
    private static async Task<HttpResponseMessage> UploadAsync(HttpClient client, byte[] zip)
    {
        var page = await client.GetStringAsync(new Uri("/admin/backup", UriKind.Relative));
        using var token = new StringContent(Forms.Token().Match(page).Groups[1].Value);
        using var file = new ByteArrayContent(zip);
        using var form = new MultipartFormDataContent
        {
            { token, "__RequestVerificationToken" },
            { file, "file", "backup.zip" },
        };
        return await client.PostAsync(new Uri("/admin/backup/import", UriKind.Relative), form);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, string page, params (string Name, string Value)[] fields)
    {
        var token = Forms.Token().Match(page).Groups[1].Value;
        using var form = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), new("__RequestVerificationToken", token)]);
        return await client.PostAsync(new Uri(path, UriKind.Relative), form);
    }

    // Media in files, but one name can't be written, as when storage gives up partway.
    private sealed class FailingMedia(Weesite.Content.Sources.IMediaStore inner, string unwritable) : Weesite.Content.Sources.IMediaStore
    {
        public Task<Weesite.Content.Sources.MediaFile?> OpenAsync(string name, CancellationToken cancellationToken) => inner.OpenAsync(name, cancellationToken);

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellationToken) => inner.ListAsync(cancellationToken);

        public Task WriteAsync(string name, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            name == unwritable ? throw new IOException("The storage gave up.") : inner.WriteAsync(name, data, cancellationToken);

        public Task<bool> DeleteAsync(string name, CancellationToken cancellationToken) => inner.DeleteAsync(name, cancellationToken);
    }

    private static Regex Overwrite(string path) => new($"name=\"overwrite\" value=\"({Regex.Escape(path)}\\|[0-9a-f]{{32}})\"");
}
