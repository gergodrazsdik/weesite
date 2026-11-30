using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;

namespace Weesite.Web.Tests;

/// <summary>The scripts' import map and preloads (T-0225, F-0273).</summary>
[ClassDataSource<SharedSite>(Shared = SharedType.PerTestSession)]
internal sealed partial class ModuleMapTests(SharedSite shared)
{
    [Test]
    [Arguments("/", false)]
    [Arguments("/blog/hello-world", false)]
    [Arguments("/no-such-page", false)]
    [Arguments("/admin/sign-in", true)]
    [Arguments("/admin/no-such-page", false)]
    public async Task Every_page_s_import_map_is_allowed_by_its_hash(string path, bool admin)
    {
        // A wrong hash would block the map, and the imports would go to the plain addresses. A
        // missing page under /admin shows the public not-found page, re-executed at its own path.
        using var client = shared.Factory.CreateClient();
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative));
        var page = await response.Content.ReadAsStringAsync();
        var map = ImportMap().Match(page);
        var modules = shared.Factory.Services.GetRequiredService<ModuleMap>();

        var hash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(map.Groups[1].Value)));
        var scriptSrc = string.Join(' ', response.Headers.GetValues("Content-Security-Policy")).Split(';').Single(d => d.Trim().StartsWith("script-src ", StringComparison.Ordinal));

        await Assert.That(map.Success).IsTrue();
        await Assert.That(map.Groups[1].Value).IsEqualTo(admin ? modules.Json : modules.PublicJson);
        await Assert.That(scriptSrc).Contains($"'sha256-{hash}'");
        await Assert.That(page.IndexOf("type=\"importmap\"", StringComparison.Ordinal)).IsLessThan(page.IndexOf("type=\"module\"", StringComparison.Ordinal));
    }

    [Test]
    public async Task Public_pages_map_only_what_their_scripts_import()
    {
        // F-0342: public pages listed the admin's modules, and Google found /admin through them.
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var imports = JsonElement.Parse(map.PublicJson).GetProperty("imports").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var all = JsonElement.Parse(map.Json).GetProperty("imports").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);

        await Assert.That(imports.Keys).Contains("/visitor-proof.js").And.Contains("/clipboard.js").And.Contains("/comments-moderation.js").And.Contains("/texts.js");
        await Assert.That(imports.Keys.Where(k => k.StartsWith("/admin/", StringComparison.Ordinal) || !k.StartsWith('/', StringComparison.Ordinal))).IsEmpty();
        await Assert.That(imports.Values.Where(v => v.Contains("/admin/", StringComparison.Ordinal) || v.Contains("/lib/", StringComparison.Ordinal))).IsEmpty();
        // Each the same address as in the admin's map.
        await Assert.That(imports.Where(i => all[i.Key] != i.Value)).IsEmpty();
        await Assert.That(map.PublicHash).IsNotEqualTo(map.Hash);
        await Assert.That(map.Allow("script-src 'self'; style-src 'self'")).IsEqualTo($"script-src 'self' {map.Hash} {map.PublicHash}; style-src 'self'");
        await Assert.That(map.JsonFor("/admin")).IsEqualTo(map.Json);
        await Assert.That(map.JsonFor("/ADMIN/edit")).IsEqualTo(map.Json);
        await Assert.That(map.JsonFor("/administration")).IsEqualTo(map.PublicJson);
        await Assert.That(map.JsonFor("/oauth/authorize")).IsEqualTo(map.PublicJson);
    }

    [Test]
    public async Task No_public_script_needs_the_admin_s_map()
    {
        // The public map is enough for every script a public page can load: none outside admin/
        // reaches a module only the admin's map has.
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var publicAddresses = JsonElement.Parse(map.PublicJson).GetProperty("imports").EnumerateObject().Select(p => p.Value.GetString()).ToHashSet(StringComparer.Ordinal);
        var web = Path.Combine(Weesite.Tests.RepoPaths.Root, "src", "Weesite.Web", "wwwroot");

        foreach (var script in Directory.EnumerateFiles(web, "*.js").Select(Path.GetFileName))
        {
            await Assert.That(map.PreloadsOf(script!).Where(p => !publicAddresses.Contains(p))).IsEmpty().Because(script!);
        }
    }

    // The year-long caching itself comes from the published app's asset manifest; a test host
    // runs from the build's, which says no-cache. What the app adds must not undo it (F-0281).
    [Test]
    public async Task Each_imported_module_goes_to_its_fingerprinted_address_and_nothing_forbids_caching_it()
    {
        using var client = shared.Factory.CreateClient();
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var imports = JsonElement.Parse(map.Json).GetProperty("imports").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);

        // The site's own imports, and Lit's (T-0226) by the names its modules use: only what the
        // site's scripts reach, not every module Lit ships, and never a development or Node build.
        await Assert.That(imports.Keys).Contains("/visitor-proof.js").And.Contains("/visitor-proof-kdf.js").And.Contains("/clipboard.js").And.Contains("/admin/md-edits.js").And.Contains("/admin/dialog-controller.js").And.Contains("/texts.js")
            .And.Contains("/admin/files.js").And.Contains("/admin/scroll-sync.js").And.Contains("lit").And.Contains("lit/directives/live.js").And.Contains("lit-html");
        await Assert.That(imports.Values.Where(v => v.Contains("/development/", StringComparison.Ordinal) || v.Contains("/node/", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(imports.Keys.Where(k => k.Contains("directives/", StringComparison.Ordinal) && !k.Contains("live", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(map.Json.Length).IsLessThan(3_000);
        foreach (var (name, address) in imports)
        {
            using var response = await client.GetAsync(new Uri(address, UriKind.Relative));
            await Assert.That(address).IsNotEqualTo(name);
            await Assert.That(address).EndsWith(".js");
            await Assert.That(response.IsSuccessStatusCode).IsTrue();
            await Assert.That(response.Headers.CacheControl?.NoStore).IsNotEqualTo(true);
        }
    }

    [Test]
    public async Task Admin_pages_are_not_stored_but_the_admin_s_scripts_may_be()
    {
        // F-0281: the admin's headers put no-store on its static scripts too.
        using var client = shared.Factory.CreateClient();
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var script = JsonElement.Parse(map.Json).GetProperty("imports").GetProperty("/admin/md-edits.js").GetString()!;

        using var page = await client.GetAsync(new Uri("/admin/sign-in", UriKind.Relative));
        using var file = await client.GetAsync(new Uri(script, UriKind.Relative));

        await Assert.That(page.Headers.CacheControl?.NoStore).IsTrue();
        await Assert.That(file.Headers.CacheControl?.NoStore).IsNotEqualTo(true);
        await Assert.That(string.Join(' ', file.Headers.GetValues("X-Robots-Tag"))).IsEqualTo("noindex, nofollow");
    }

    [Test]
    public async Task A_script_preloads_what_it_imports_and_what_those_import()
    {
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var imports = JsonElement.Parse(map.Json).GetProperty("imports");

        await Assert.That(map.PreloadsOf("comments.js")).IsEquivalentTo(
            [imports.GetProperty("/comment-parts.js").GetString(), imports.GetProperty("/comment-text.js").GetString(), imports.GetProperty("/status.js").GetString(), imports.GetProperty("/stored.js").GetString(), imports.GetProperty("/visitor-proof.js").GetString(), imports.GetProperty("/texts.js").GetString(), imports.GetProperty("/visitor-proof-kdf.js").GetString()],
            TUnit.Assertions.Enums.CollectionOrdering.Matching);
        // The editor in Lit (T-0228): its modules, the dialog controller and Lit, each once.
        string[] editor = ["/admin/dialog-controller.js", "/admin/md-autosave.js", "/admin/md-code-dialog.js", "/admin/md-edits.js", "/admin/md-languages.js", "/admin/md-toolbar.js", "/admin/scroll-sync.js", "/stored.js", "/texts.js", "lit", "lit-html", "lit/directives/live.js"];
        await Assert.That(map.PreloadsOf("admin/ws-md-editor.js")).Contains(imports.GetProperty("lit").GetString()!).And.HasDistinctItems();
        foreach (var module in editor)
        {
            await Assert.That(map.PreloadsOf("admin/ws-md-editor.js")).Contains(imports.GetProperty(module).GetString()!).Because(module);
        }

        await Assert.That(map.PreloadsOf("admin/ws-menu-editor.js")).Contains(imports.GetProperty("lit").GetString()!)
            .And.Contains(imports.GetProperty("lit-html").GetString()!).And.Contains(imports.GetProperty("/admin/menu-rows.js").GetString()!).And.Contains(imports.GetProperty("/texts.js").GetString()!);
        await Assert.That(map.PreloadsOf("admin/ws-theme-editor.js")).Contains(imports.GetProperty("lit").GetString()!)
            .And.Contains(imports.GetProperty("lit/directives/live.js").GetString()!).And.Contains(imports.GetProperty("/admin/theme-colours.js").GetString()!).And.Contains(imports.GetProperty("/texts.js").GetString()!);
        await Assert.That(map.PreloadsOf("admin/ws-media-picker.js")).Contains(imports.GetProperty("lit").GetString()!)
            .And.Contains(imports.GetProperty("lit-html").GetString()!).And.Contains(imports.GetProperty("/admin/files.js").GetString()!).And.Contains(imports.GetProperty("/texts.js").GetString()!);
        // The analytics page in Lit (T-0228), its dialog on the controller, its values in a module of their own.
        string[] analytics = ["/admin/analytics-state.js", "/admin/dialog-controller.js", "/stored.js", "/texts.js", "lit", "lit-html"];
        await Assert.That(map.PreloadsOf("admin/analytics.js")).HasDistinctItems();
        foreach (var module in analytics)
        {
            await Assert.That(map.PreloadsOf("admin/analytics.js")).Contains(imports.GetProperty(module).GetString()!).Because(module);
        }

        // The editor's form imports its tag input, a Lit component (T-0228).
        await Assert.That(map.PreloadsOf("admin/editor-form.js")).Contains(imports.GetProperty("/admin/ws-tag-input.js").GetString()!)
            .And.Contains(imports.GetProperty("lit").GetString()!).And.Contains(imports.GetProperty("lit/directives/live.js").GetString()!);
        await Assert.That(map.PreloadsOf("post-contents.js")).IsEmpty();
        await Assert.That(map.PreloadsOf("article.js")).IsEquivalentTo([imports.GetProperty("/dialog.js").GetString()]);
        await Assert.That(map.PreloadsOf("no-such-script.js")).IsEmpty();
    }

    // comments.js imports its moderation only for moderators (T-0214): mapped, so it loads from its
    // fingerprinted address, but not preloaded for every visitor.
    [Test]
    public async Task A_dynamic_import_is_mapped_but_not_preloaded()
    {
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var moderation = JsonElement.Parse(map.Json).GetProperty("imports").GetProperty("/comments-moderation.js").GetString()!;

        await Assert.That(moderation).StartsWith("/comments-moderation.");
        await Assert.That(map.PreloadsOf("comments.js")).DoesNotContain(moderation);
    }

    [Test]
    public async Task A_page_preloads_its_scripts_imports_before_the_script()
    {
        using var client = shared.Factory.CreateClient();
        var map = shared.Factory.Services.GetRequiredService<ModuleMap>();
        var page = await client.GetStringAsync(new Uri("/admin/sign-in", UriKind.Relative));

        // Every page's submit-once.js imports nothing: no preload for it, and its script as before.
        await Assert.That(map.PreloadsOf("submit-once.js")).IsEmpty();
        await Assert.That(page).Contains("<script type=\"module\" src=\"/submit-once.");
        await Assert.That(page).DoesNotContain("rel=\"modulepreload\" href=\"/visitor-proof");
    }

    [Test]
    public async Task The_web_root_has_no_package_manifest_for_the_dependency_graph_to_read()
    {
        // F-0282: a vendored package.json put Lit's devDependencies (esbuild) in GitHub's dependency
        // graph, as though the site used them: a false alert, and a failing security update.
        var web = Path.Combine(Weesite.Tests.RepoPaths.Root, "src", "Weesite.Web", "wwwroot");

        await Assert.That(Directory.EnumerateFiles(web, "package*.json", SearchOption.AllDirectories)).IsEmpty();
        await Assert.That(Directory.EnumerateFiles(Path.Combine(web, "lib"), "exports.json", SearchOption.AllDirectories).Count()).IsEqualTo(4);
    }

    [GeneratedRegex("""<script type="importmap">(.*?)</script>""", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex ImportMap();
}
