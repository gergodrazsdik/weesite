using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticAssets;
using Microsoft.Extensions.FileProviders;

namespace Weesite.Web;

/// <summary>
/// The browser scripts' import map and preloads (T-0225, F-0273). A page loads its scripts at
/// their fingerprinted addresses, cached for a year, but a module imports another by its plain
/// name (<c>./visitor-proof.js</c>), which isn't fingerprinted and is checked again at every
/// load. The map sends each imported module to its fingerprinted address too, and
/// <see cref="PreloadsOf"/> lists what a page script imports, so a first visit fetches the chain
/// at once rather than one module after another.
/// </summary>
/// <remarks>
/// <para>
/// The map is an inline script, so the Content Security Policy allows it by its hash
/// (<see cref="Allow"/>): the page and the header take the text from this one place. Its keys are
/// addresses from the site's root, which is what a module's <c>./name.js</c> resolves to, not
/// <c>./name.js</c> as ASP.NET's <c>ImportMap</c> writes them, which would resolve against each
/// page's own path, as the site has no <c>&lt;base&gt;</c>.
/// </para>
/// <para>
/// Two fixed maps (F-0342): the admin's, with every imported module, and the public site's, with
/// only what its own scripts import, so public pages don't list the admin's modules for crawlers
/// to find. <see cref="JsonFor"/> picks one by the page's path, and the policy allows both.
/// </para>
/// <para>
/// Built once, from the static assets' endpoints (each fingerprinted address has its file's name
/// as its label) and the scripts' own static imports. A worker's script isn't mapped: import maps
/// don't reach workers.
/// </para>
/// </remarks>
/// <param name="endpoints">The app's endpoints, the static assets among them.</param>
/// <param name="environment">The web root, to read the scripts' imports.</param>
internal sealed partial class ModuleMap(EndpointDataSource endpoints, IWebHostEnvironment environment)
{
    // Where the vendored browser packages are (scripts/vendor.sh, T-0226).
    private const string Lib = "lib/";

    // The admin's scripts: what only they import is in the admin's map alone (F-0342).
    private const string Admin = "admin/";

    private readonly Lazy<State> _state = new(() => Build(endpoints, environment));

    /// <summary>
    /// Gets the text of the admin's <c>&lt;script type="importmap"&gt;</c> element, with every module
    /// a script imports; empty when no module imports another.
    /// </summary>
    public string Json => _state.Value.Admin.Json;

    /// <summary>Gets the admin's map's CSP source, such as <c>'sha256-…'</c>; empty without a map.</summary>
    public string Hash => _state.Value.Admin.Hash;

    /// <summary>
    /// Gets the public site's map: only what the public pages' scripts import, so its pages don't
    /// list the admin's modules (F-0342); empty when they import nothing.
    /// </summary>
    public string PublicJson => _state.Value.Public.Json;

    /// <summary>Gets the public site's map's CSP source; empty without a map.</summary>
    public string PublicHash => _state.Value.Public.Hash;

    /// <summary>
    /// Gets the map for a page at a path: the admin's under <c>/admin</c>, where its scripts load,
    /// and the public site's elsewhere. An admin's script is never on a page outside <c>/admin</c>.
    /// </summary>
    /// <param name="path">The request's path.</param>
    /// <returns>The map's text; empty without a map.</returns>
    public string JsonFor(PathString path) =>
        path.StartsWithSegments("/admin", StringComparison.OrdinalIgnoreCase) ? Json : PublicJson;

    /// <summary>Gets the fingerprinted addresses of what a page script imports, directly or through another module.</summary>
    /// <param name="script">The script's file in the web root, such as <c>comments.js</c>.</param>
    /// <returns>The addresses, those imported first first; empty for a script that imports nothing.</returns>
    public IReadOnlyList<string> PreloadsOf(string script) =>
        _state.Value.Preloads.TryGetValue(script, out var preloads) ? preloads : [];

    /// <summary>
    /// Gets a Content Security Policy that allows the maps besides the site's own scripts: both of
    /// them, each by its hash, so a page that a status code or an error re-executes elsewhere is
    /// allowed whichever map it renders.
    /// </summary>
    /// <param name="policy">A policy with <c>script-src 'self'</c>.</param>
    /// <returns>The policy with the maps' hashes in <c>script-src</c>.</returns>
    public string Allow(string policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var hashes = string.Join(' ', new[] { Hash, PublicHash }.Where(h => h.Length > 0).Distinct(StringComparer.Ordinal));
        return hashes.Length == 0 ? policy : policy.Replace("script-src 'self'", $"script-src 'self' {hashes}", StringComparison.Ordinal);
    }

    private static State Build(EndpointDataSource endpoints, IWebHostEnvironment environment)
    {
        // A script's fingerprinted address, by its file: the identity encoding's descriptor. The
        // site's own scripts and its vendored packages: not the framework's and NuGet packages'
        // (_framework/, _content/), such as Development's hot reload script.
        var fingerprinted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var descriptor in endpoints.Endpoints.Select(e => e.Metadata.GetMetadata<StaticAssetDescriptor>()).OfType<StaticAssetDescriptor>())
        {
            if (descriptor.Selectors.Count == 0
                && descriptor.Properties.FirstOrDefault(p => p.Name == "label")?.Value is { } label
                && label.EndsWith(".js", StringComparison.Ordinal)
                && !label.StartsWith('_', StringComparison.Ordinal))
            {
                fingerprinted.TryAdd(label, "/" + descriptor.Route);
            }
        }

        var files = environment.WebRootFileProvider;
        var packages = Packages(files);

        // Each script's imports: the specifier it writes (the map's key) and the file it means.
        var imports = fingerprinted.Keys.ToDictionary(
            script => script,
            script => ImportsOf(files, script, packages).Where(i => fingerprinted.ContainsKey(i.File)).ToList(),
            StringComparer.Ordinal);

        // Only what the site's own scripts reach: Lit's core, not every module it ships. The admin's
        // map from all of them; the public site's from the scripts outside admin/ (F-0342).
        Map MapOf(IEnumerable<string> scripts)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
            var next = new Queue<string>(scripts);
            while (next.TryDequeue(out var script))
            {
                foreach (var (specifier, file, _) in imports[script])
                {
                    map[specifier] = fingerprinted[file];
                    if (reached.Add(file))
                    {
                        next.Enqueue(file);
                    }
                }
            }

            if (map.Count == 0)
            {
                return new Map("", "");
            }

            var json = JsonSerializer.Serialize(new Dictionary<string, SortedDictionary<string, string>> { ["imports"] = map });
            return new Map(json, $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(json)))}'");
        }

        List<string> own = [.. fingerprinted.Keys.Where(s => !s.StartsWith(Lib, StringComparison.Ordinal))];
        var admin = MapOf(own);
        if (admin.Json.Length == 0)
        {
            return new State(admin, admin, []);
        }

        var preloads = imports.Keys.ToFrozenDictionary(
            script => script,
            script => (IReadOnlyList<string>)[.. Reachable(script, imports).Select(s => fingerprinted[s])],
            StringComparer.Ordinal);
        return new State(admin, MapOf(own.Where(s => !s.StartsWith(Admin, StringComparison.Ordinal))), preloads);
    }

    // The modules a script reaches through its static imports, breadth first, each once.
    private static List<string> Reachable(string script, Dictionary<string, List<Import>> imports)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { script };
        var order = new List<string>();
        var next = new Queue<string>([script]);
        while (next.TryDequeue(out var current))
        {
            // Not what it imports only when it needs it (import()): that's for some visitors only (T-0214).
            foreach (var target in (imports.GetValueOrDefault(current) ?? []).Where(i => !i.Dynamic).Select(i => i.File))
            {
                if (seen.Add(target))
                {
                    order.Add(target);
                    next.Enqueue(target);
                }
            }
        }

        return order;
    }

    // A script's imports, as the specifier it writes and the file in the web root it means: a module
    // beside or above it (./name.js, ../name.js), or a vendored package by its name (lit-html,
    // @lit/reactive-element, lit-html/directives/repeat.js). Anything else is left out. A dynamic
    // import(), with a string, is mapped too but not preloaded (T-0214); a static one wins.
    private static List<Import> ImportsOf(IFileProvider files, string script, IReadOnlyDictionary<string, Package> packages)
    {
        if (Read(files, script) is not { } text)
        {
            return [];
        }

        var folder = script.Contains('/', StringComparison.Ordinal) ? script[..(script.LastIndexOf('/', StringComparison.Ordinal) + 1)] : "";
        var found = new List<Import>();
        var specifiers = StaticImport().Matches(text).Select(m => (Specifier: m.Groups["specifier"].Value, Dynamic: false))
            .Concat(DynamicImport().Matches(text).Select(m => (Specifier: m.Groups["specifier"].Value, Dynamic: true)))
            .DistinctBy(s => s.Specifier, StringComparer.Ordinal);
        foreach (var (specifier, dynamic) in specifiers)
        {
            if (specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
            {
                if (specifier.EndsWith(".js", StringComparison.Ordinal) && Normalize(folder + specifier) is { } file)
                {
                    found.Add(new Import("/" + file, file, dynamic));
                }

                continue;
            }

            // The longest package name the specifier starts with: @lit/reactive-element, not lit.
            var package = packages.Values
                .Where(p => specifier == p.Name || specifier.StartsWith(p.Name + "/", StringComparison.Ordinal))
                .MaxBy(p => p.Name.Length);
            if (package is not null && package.Resolve(specifier == package.Name ? "." : "./" + specifier[(package.Name.Length + 1)..]) is { } target
                && Normalize(package.Folder + target[2..]) is { } resolved)
            {
                found.Add(new Import(specifier, resolved, dynamic));
            }
        }

        return found;
    }

    // The vendored packages in lib/, by name, with what they export: exports.json, which
    // scripts/vendor.sh writes from each package.json (F-0282).
    private static Dictionary<string, Package> Packages(IFileProvider files)
    {
        var packages = new Dictionary<string, Package>(StringComparer.Ordinal);
        foreach (var folder in Folders(files, Lib.TrimEnd('/')))
        {
            if (Read(files, folder + "/exports.json") is not { } json)
            {
                continue;
            }

            using var manifest = JsonDocument.Parse(json);
            if (manifest.RootElement.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } packageName)
            {
                var exports = manifest.RootElement.TryGetProperty("exports", out var e) ? e.Clone() : default;
                packages[packageName] = new Package(packageName, folder + "/", exports);
            }
        }

        return packages;
    }

    // The folders a package can be in: lib/name and lib/@scope/name.
    private static IEnumerable<string> Folders(IFileProvider files, string lib)
    {
        foreach (var entry in files.GetDirectoryContents(lib).Where(e => e.IsDirectory))
        {
            if (entry.Name.StartsWith('@', StringComparison.Ordinal))
            {
                foreach (var scoped in files.GetDirectoryContents($"{lib}/{entry.Name}").Where(e => e.IsDirectory))
                {
                    yield return $"{lib}/{entry.Name}/{scoped.Name}";
                }
            }
            else
            {
                yield return $"{lib}/{entry.Name}";
            }
        }
    }

    private static string? Read(IFileProvider files, string path)
    {
        var file = files.GetFileInfo(path);
        if (!file.Exists || file.IsDirectory)
        {
            return null;
        }

        using var stream = file.CreateReadStream();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    // A path with its . and .. segments resolved; null when it climbs out of the web root.
    private static string? Normalize(string path)
    {
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    return null;
                }

                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            parts.Add(part);
        }

        return string.Join('/', parts);
    }

    // import … from "x", export … from "x", or import "x"; minified too, without the spaces.
    [GeneratedRegex("""(?:\bfrom|\bimport)\s*["'](?<specifier>[@A-Za-z0-9_./-]+)["']""", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex StaticImport();

    // import("x"), with a string literal: a module loaded only when it's needed (T-0214).
    [GeneratedRegex("""\bimport\(\s*["'](?<specifier>[@A-Za-z0-9_./-]+)["']\s*\)""", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex DynamicImport();

    private sealed record Import(string Specifier, string File, bool Dynamic);

    // A vendored package: its name, its folder in the web root, and its exports.
    private sealed record Package(string Name, string Folder, JsonElement Exports)
    {
        // The file a subpath (".", "./directives/repeat.js") means, for a browser: the export's
        // "browser" or "default" condition, never "development" or "node". Without exports, the
        // subpath itself.
        public string? Resolve(string subpath)
        {
            if (Exports.ValueKind != JsonValueKind.Object)
            {
                return subpath == "." ? null : subpath;
            }

            return Exports.TryGetProperty(subpath, out var entry) ? Pick(entry) : null;
        }

        private static string? Pick(JsonElement entry) => entry.ValueKind switch
        {
            JsonValueKind.String => entry.GetString(),
            JsonValueKind.Object => entry.TryGetProperty("browser", out var browser) && Pick(browser) is { } b ? b
                : entry.TryGetProperty("default", out var fallback) ? Pick(fallback) : null,
            _ => null,
        };
    }

    // A map's text and its CSP source; both empty without a map.
    private sealed record Map(string Json, string Hash);

    private sealed record State(Map Admin, Map Public, FrozenDictionary<string, IReadOnlyList<string>> Preloads);
}
