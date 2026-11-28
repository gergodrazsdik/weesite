using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.StaticAssets;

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
/// Built once, from the static assets' endpoints (each fingerprinted address has its file's name
/// as its label) and the scripts' own static imports. A worker's script isn't mapped: import maps
/// don't reach workers.
/// </para>
/// </remarks>
/// <param name="endpoints">The app's endpoints, the static assets among them.</param>
/// <param name="environment">The web root, to read the scripts' imports.</param>
internal sealed partial class ModuleMap(EndpointDataSource endpoints, IWebHostEnvironment environment)
{
    private readonly Lazy<State> _state = new(() => Build(endpoints, environment));

    /// <summary>Gets the text of the <c>&lt;script type="importmap"&gt;</c> element; empty when no module imports another.</summary>
    public string Json => _state.Value.Json;

    /// <summary>Gets the map's CSP source, such as <c>'sha256-…'</c>; empty without a map.</summary>
    public string Hash => _state.Value.Hash;

    /// <summary>Gets the fingerprinted addresses of what a page script imports, directly or through another module.</summary>
    /// <param name="script">The script's file in the web root, such as <c>comments.js</c>.</param>
    /// <returns>The addresses, those imported first first; empty for a script that imports nothing.</returns>
    public IReadOnlyList<string> PreloadsOf(string script) =>
        _state.Value.Preloads.TryGetValue(script, out var preloads) ? preloads : [];

    /// <summary>Gets a Content Security Policy that allows the map besides the site's own scripts.</summary>
    /// <param name="policy">A policy with <c>script-src 'self'</c>.</param>
    /// <returns>The policy with the map's hash in <c>script-src</c>.</returns>
    public string Allow(string policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return Hash.Length == 0 ? policy : policy.Replace("script-src 'self'", $"script-src 'self' {Hash}", StringComparison.Ordinal);
    }

    private static State Build(EndpointDataSource endpoints, IWebHostEnvironment environment)
    {
        // A script's fingerprinted address, by its file: the identity encoding's descriptor. The
        // site's own scripts only: not the framework's and packages' (_framework/, _content/), such
        // as Development's hot reload script.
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

        var imports = fingerprinted.Keys.ToDictionary(
            script => script,
            script => ImportsOf(environment.WebRootFileProvider, script).Where(fingerprinted.ContainsKey).ToList(),
            StringComparer.Ordinal);
        var imported = imports.Values.SelectMany(i => i).ToHashSet(StringComparer.Ordinal);
        if (imported.Count == 0)
        {
            return new State("", "", FrozenDictionary<string, IReadOnlyList<string>>.Empty);
        }

        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var script in imported)
        {
            map["/" + script] = fingerprinted[script];
        }

        var json = JsonSerializer.Serialize(new Dictionary<string, SortedDictionary<string, string>> { ["imports"] = map });
        var hash = $"'sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(json)))}'";
        var preloads = imports.Keys.ToFrozenDictionary(
            script => script,
            script => (IReadOnlyList<string>)[.. Reachable(script, imports).Select(s => fingerprinted[s])],
            StringComparer.Ordinal);
        return new State(json, hash, preloads);
    }

    // The modules a script reaches through its imports, breadth first, each once.
    private static List<string> Reachable(string script, Dictionary<string, List<string>> imports)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal) { script };
        var order = new List<string>();
        var next = new Queue<string>([script]);
        while (next.TryDequeue(out var current))
        {
            foreach (var target in imports.GetValueOrDefault(current) ?? [])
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

    // A script's static imports of modules beside it (./name.js), as files in the web root.
    private static IEnumerable<string> ImportsOf(Microsoft.Extensions.FileProviders.IFileProvider files, string script)
    {
        var file = files.GetFileInfo(script);
        if (!file.Exists || file.IsDirectory)
        {
            return [];
        }

        string text;
        using (var stream = file.CreateReadStream())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            text = reader.ReadToEnd();
        }

        var folder = script.Contains('/', StringComparison.Ordinal) ? script[..(script.LastIndexOf('/', StringComparison.Ordinal) + 1)] : "";
        return [.. StaticImport().Matches(text).Select(m => folder + m.Groups["name"].Value).Distinct(StringComparer.Ordinal)];
    }

    // import … from "./name.js", or import "./name.js"; minified too, without the spaces.
    [GeneratedRegex("""(?:\bfrom|\bimport)\s*["']\./(?<name>[A-Za-z0-9_.-]+\.js)["']""", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant)]
    private static partial Regex StaticImport();

    private sealed record State(string Json, string Hash, FrozenDictionary<string, IReadOnlyList<string>> Preloads);
}
