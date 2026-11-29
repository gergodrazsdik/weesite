// The MCP test runner for the mcp-test skill: every test of both MCP endpoints over HTTP, each
// call timed. It signs in with its own OAuth client (the editor consents in the browser), keeps
// that client and its grant in ~/.cache/weesite-mcp-test, and writes the results as JSON.
//
//   dotnet run .claude/skills/mcp-test/McpTest.cs -- --site https://example.com --consent drafts|publish
//       [--lifecycle] [--report results.json] [--wait 180] [--open]
//
// --consent says which grant the run needs. When the cached grant allows something else, the
// runner revokes it and asks for a new consent. --lifecycle ends the run with the token tests
// (refresh rotation, reuse detection, revocation), which revoke the grant: the next run asks again.
#:property TreatWarningsAsErrors=false
#:property PublishAot=false
#:property EnableNETAnalyzers=false
#:property GenerateDocumentationFile=false
#:property NoWarn=$(NoWarn);CS1591;IDE0005;IDE0008;IDE0058;IDE0011;IDE0022;IDE0046;IDE0045;IDE0010;IDE0072

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

var options = Options.Parse(args);
var runner = new Runner(options);
var exit = await runner.RunAsync();
return exit;

internal sealed record Options(Uri Site, string Consent, bool Lifecycle, string Report, int Wait, bool Open)
{
    public static Options Parse(string[] args)
    {
        string? Get(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
        var site = Get("--site") ?? throw new ArgumentException("--site https://<site> is required.");
        var consent = Get("--consent") ?? "drafts";
        if (consent is not ("drafts" or "edit" or "publish"))
        {
            throw new ArgumentException("--consent is drafts, edit or publish.");
        }

        return new Options(
            new Uri(site.TrimEnd('/')),
            consent,
            args.Contains("--lifecycle"),
            Get("--report") ?? Path.Combine(Path.GetTempPath(), $"mcp-test-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json"),
            int.TryParse(Get("--wait"), out var wait) ? wait : 180,
            args.Contains("--open"));
    }
}

internal sealed record Result(string Group, string Name, bool Passed, string Detail, double Ms, int? Status);

internal sealed record Cache(string? ClientId, string? RefreshToken);

internal sealed class Runner(Options options)
{
    // A 64×40 grey gradient PNG (ImageMagick, metadata stripped).
    private const string TestImage =
        "iVBORw0KGgoAAAANSUhEUgAAAEAAAAAoEAIAAACRPLf9AAAAz0lEQVRo3u3ayw3DMAwE0QRgRWIpdnlJTz74mFqWOaiIOXheBQIEr/jx+7ru+/d7CVLTc86HPsZzVVYOL4BT6ZzxAjCVnnO+9DGeq9I5/AI4NSs+wqAdQV4AxgiCVYwgVKXnjFUQptI2YqSaNoJIlTV2wiAjCFYxglBGEKymcziM4ziOhjkLgrkRgxlBMJfysD2OtgrCOI6GWQXB3IjBXMrDLENhlR4bMdAeR1uGYirLCCLVGEEoH2GYnTDMKgi2I8gqCOOPWbDKMoJIVkGwP+ZSpiRERKkxAAAAAElFTkSuQmCC";

    private readonly HttpClient _http = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    private readonly List<Result> _results = [];
    private readonly string _cachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "weesite-mcp-test", options.Site.Host + ".json");

    private string? _access;
    private string _siteName = "";
    private int _id;

    private string Base => options.Site.ToString().TrimEnd('/');

    public async Task<int> RunAsync()
    {
        Console.WriteLine($"MCP tests on {Base}, consent: {options.Consent}{(options.Lifecycle ? ", with the token lifecycle" : "")}");
        await WakeAsync();
        await DiscoveryAsync();
        await PublicAsync();
        if (!await SignInAsync())
        {
            Write();
            return 2;
        }

        await EditorReadAsync();
        await EditorWritesAsync();
        if (options.Consent == "drafts")
        {
            await DraftsOnlyAsync();
        }
        else if (options.Consent == "edit")
        {
            await EditsOnlyAsync();
        }
        else
        {
            await PublishCycleAsync();
        }

        await CommentsAsync();
        if (options.Lifecycle)
        {
            await LifecycleAsync();
        }

        Write();
        return _results.All(r => r.Passed) ? 0 : 1;
    }

    // An environment that scales to zero needs up to a minute to start (F-0063).
    private async Task WakeAsync()
    {
        var watch = Stopwatch.StartNew();
        int? status = null;
        while (watch.Elapsed < TimeSpan.FromSeconds(options.Wait))
        {
            try
            {
                using var response = await _http.GetAsync(new Uri(Base + "/health"));
                status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    break;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                status = null;
            }

            Console.WriteLine($"  waiting for the site to start ({watch.Elapsed.TotalSeconds:0} s)…");
            await Task.Delay(TimeSpan.FromSeconds(5));
        }

        Add("Warm-up", "The site answers /health", status == 200, $"ready after {watch.Elapsed.TotalSeconds:0.0} s", watch.Elapsed.TotalMilliseconds, status);
    }

    private async Task DiscoveryAsync()
    {
        const string G = "Discovery and sign-in";
        await StepAsync(G, "Authorization server metadata", async () =>
        {
            var (status, json) = await GetJsonAsync("/.well-known/oauth-authorization-server");
            var ok = status == 200 && json?["issuer"]?.GetValue<string>() == Base
                && json["code_challenge_methods_supported"]?.AsArray().Any(m => m?.GetValue<string>() == "S256") == true;
            return (ok, $"issuer {json?["issuer"]}", status);
        });
        await StepAsync(G, "Protected resource metadata names the server", async () =>
        {
            var (status, json) = await GetJsonAsync("/.well-known/oauth-protected-resource/mcp/editor");
            var ok = status == 200 && json?["resource"]?.GetValue<string>() == Base + "/mcp/editor"
                && json["authorization_servers"]?[0]?.GetValue<string>() == Base;
            return (ok, $"resource {json?["resource"]}", status);
        });
        await StepAsync(G, "/mcp/editor without a token: 401 with the metadata URL", async () =>
        {
            using var response = await PostRpcRawAsync("/mcp/editor", "initialize", Initialize(), null);
            var header = response.Headers.WwwAuthenticate.ToString();
            return ((int)response.StatusCode == 401 && header.Contains("resource_metadata=", StringComparison.Ordinal), header, (int)response.StatusCode);
        });
        await StepAsync(G, "/mcp/editor with a bad token: 401 invalid_token", async () =>
        {
            using var response = await PostRpcRawAsync("/mcp/editor", "initialize", Initialize(), "not-a-token");
            var header = response.Headers.WwwAuthenticate.ToString();
            return ((int)response.StatusCode == 401 && header.Contains("invalid_token", StringComparison.Ordinal), header, (int)response.StatusCode);
        });
        await StepAsync(G, "Registration refuses a non-loopback http redirect", async () =>
        {
            using var response = await _http.PostAsJsonAsync(new Uri(Base + "/oauth/register"), new { client_name = "refused", redirect_uris = new[] { "http://example.com/cb" } });
            var json = await ReadJsonAsync(response);
            return ((int)response.StatusCode == 400 && json?["error"]?.GetValue<string>() == "invalid_redirect_uri", $"{json?["error"]}", (int)response.StatusCode);
        });
        await StepAsync(G, "The token endpoint refuses an unknown code", async () =>
        {
            using var form = new FormUrlEncodedContent([new("grant_type", "authorization_code"), new("code", "nope"), new("client_id", "nope"), new("code_verifier", new string('a', 43))]);
            using var response = await _http.PostAsync(new Uri(Base + "/oauth/token"), form);
            var json = await ReadJsonAsync(response);
            return ((int)response.StatusCode == 400 && json?["error"]?.GetValue<string>() == "invalid_grant", $"{json?["error"]}", (int)response.StatusCode);
        });
        await StepAsync(G, "Authorizing needs the editor sign-in", async () =>
        {
            using var response = await _http.GetAsync(new Uri(Base + "/oauth/authorize?response_type=code&client_id=x&redirect_uri=http%3A%2F%2F127.0.0.1%2Fcb"));
            var location = response.Headers.Location?.ToString() ?? "";
            return ((int)response.StatusCode == 302 && location.Contains("/admin/sign-in", StringComparison.Ordinal), location, (int)response.StatusCode);
        });
    }

    private async Task PublicAsync()
    {
        const string G = "Public endpoint /mcp";
        await StepAsync(G, "initialize: the site introduces itself", async () =>
        {
            var (status, message) = await RpcAsync("/mcp", "initialize", Initialize(), null);
            var info = message?["result"]?["serverInfo"];
            _siteName = info?["title"]?.GetValue<string>() ?? "";
            return (status == 200 && _siteName.Length > 0, $"\"{_siteName}\" ({info?["name"]})", status);
        });
        await StepAsync(G, "tools/list: three read-only tools", async () =>
        {
            var (status, message) = await RpcAsync("/mcp", "tools/list", new JsonObject(), null);
            var tools = message?["result"]?["tools"]?.AsArray() ?? [];
            var names = tools.Select(t => t?["name"]?.GetValue<string>()).Order().ToList();
            var ok = names.SequenceEqual(["get_content", "list_content", "search_content"])
                && tools.All(t => t?["annotations"]?["readOnlyHint"]?.GetValue<bool>() == true);
            return (ok, string.Join(", ", names), status);
        });
        string? url = null;
        await StepAsync(G, "list_content", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp", "list_content", new JsonObject { ["limit"] = 5 }, null);
            url = Regex.Match(text, "\"url\":\"([^\"]+)\"").Groups[1].Value;
            return (!isError && url.Length > 0, $"first: {url}", status);
        });
        await StepAsync(G, "search_content", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp", "search_content", new JsonObject { ["query"] = "the", ["limit"] = 3 }, null);
            return (!isError && text.StartsWith('['), $"{Regex.Matches(text, "\"url\"").Count} results", status);
        });
        await StepAsync(G, "get_content: Markdown with front matter", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp", "get_content", new JsonObject { ["url"] = url ?? "/" }, null);
            return (!isError && text.Contains("---", StringComparison.Ordinal), $"{text.Length} characters", status);
        });

        // T-0199: the editor's skill is the editor endpoint's alone.
        await StepAsync(G, "no skills or file uploads: neither declared, skills/list and the skill's file unknown", async () =>
        {
            var (_, init) = await RpcAsync("/mcp", "initialize", Initialize(), null, record: false);
            var declared = init?["result"]?["capabilities"]?["extensions"]?[SkillsExtension] is not null;
            var (status, list) = await RpcAsync("/mcp", "skills/list", new JsonObject(), null);
            var (_, read) = await RpcAsync("/mcp", "resources/read", new JsonObject { ["uri"] = SkillUri }, null, record: false);
            var files = init?["result"]?["capabilities"]?["extensions"]?["io.modelcontextprotocol/files"] is not null;
            var ok = !declared && !files && list?["error"] is not null && read?["error"] is not null;
            return (ok, $"skills declared: {declared}, files declared: {files}, skills/list: {list?["error"]?["code"]}, read: {read?["error"]?["code"]}", status);
        });
    }

    private const string SkillsExtension = "io.modelcontextprotocol/skills";
    private const string SkillUri = "skill://weesite-editor/SKILL.md";

    private async Task EditorReadAsync()
    {
        const string G = "Editor endpoint: reading";
        await StepAsync(G, "initialize: \"<site> (editor)\" with instructions", async () =>
        {
            var (status, message) = await RpcAsync("/mcp/editor", "initialize", Initialize(), _access);
            var title = message?["result"]?["serverInfo"]?["title"]?.GetValue<string>() ?? "";
            var instructions = message?["result"]?["instructions"]?.GetValue<string>() ?? "";
            return (title == _siteName + " (editor)" && instructions.Length > 0, $"\"{title}\"", status);
        });
        await StepAsync(G, "tools/list: the twenty-three editor tools", async () =>
        {
            var (status, message) = await RpcAsync("/mcp/editor", "tools/list", new JsonObject(), _access);
            var names = (message?["result"]?["tools"]?.AsArray() ?? []).Select(t => t?["name"]?.GetValue<string>()).Order().ToList();
            var ok = names.SequenceEqual(["create_item", "create_media_upload", "create_preview_link", "delete_comment", "discard_changes", "edit_item", "get_item", "get_version_diff", "list_comments", "list_items", "list_media", "list_tags", "list_versions", "markdown_guide", "moderate_comment", "preview_item", "publish_changes", "replace_media", "schedule_changes", "set_status", "set_tags", "update_item", "upload_media"]);
            return (ok, string.Join(", ", names), status);
        });
        await StepAsync(G, "list_items", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["limit"] = 50 }, _access);
            return (!isError && Regex.IsMatch(text, "\"total\":\\d+"), $"{Regex.Matches(text, "\"path\"").Count} of {Regex.Match(text, "\"total\":(\\d+)").Groups[1].Value} items", status);
        });
        await StepAsync(G, "get_item", async () =>
        {
            var (_, _, list) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["limit"] = 1 }, _access, record: false);
            var path = Regex.Match(list, "\"path\":\"([^\"]+)\"").Groups[1].Value;
            var (status, isError, text) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access);
            return (!isError && text.Contains("\"version\"", StringComparison.Ordinal), path, status);
        });
        await StepAsync(G, "list_media", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_media", new JsonObject { ["limit"] = 50 }, _access);
            return (!isError && Regex.IsMatch(text, "\"total\":\\d+"), $"{Regex.Matches(text, "\"name\"").Count} of {Regex.Match(text, "\"total\":(\\d+)").Groups[1].Value} files", status);
        });
        await StepAsync(G, "list_tags", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_tags", new JsonObject(), _access);
            return (!isError && text.Contains("\"notPublic\":", StringComparison.Ordinal), $"{Regex.Matches(text, "\"name\"").Count} tags", status);
        });

        // T-0199: the skills extension (SEP-2640) lists weesite-editor, whose file matches its manifest.
        await StepAsync(G, "skills: weesite-editor, its SKILL.md matching the manifest's digest and size", async () =>
        {
            var (_, init) = await RpcAsync("/mcp/editor", "initialize", Initialize(), _access, record: false);
            var declared = init?["result"]?["capabilities"]?["extensions"]?[SkillsExtension] is not null;
            var (status, list) = await RpcAsync("/mcp/editor", "skills/list", new JsonObject(), _access);
            var skill = (list?["result"]?["skills"]?.AsArray() ?? []).FirstOrDefault(s => s?["uri"]?.GetValue<string>() == SkillUri);
            var entry = (skill?["resources"]?.AsArray() ?? []).FirstOrDefault(r => r?["uri"]?.GetValue<string>() == SkillUri);
            var (_, read) = await RpcAsync("/mcp/editor", "resources/read", new JsonObject { ["uri"] = SkillUri }, _access, record: false);
            var bytes = Encoding.UTF8.GetBytes(read?["result"]?["contents"]?[0]?["text"]?.GetValue<string>() ?? "");
            var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            var ok = declared && skill?["frontmatter"]?["name"]?.GetValue<string>() == "weesite-editor"
                && entry?["digest"]?.GetValue<string>() == digest && entry?["size"]?.GetValue<long>() == bytes.Length;
            return (ok, $"declared: {declared}, {bytes.Length} bytes, digest {(entry?["digest"]?.GetValue<string>() == digest ? "matches" : "differs")}", status);
        });

        // T-0200: the files extension is declared; without the client declaring it, a file sent
        // out of band is refused with -32021 before anything is stored or staged.
        await StepAsync(G, "files extension: declared, add_media_file out of band needs the client's upload", async () =>
        {
            var (_, init) = await RpcAsync("/mcp/editor", "initialize", Initialize(), _access, record: false);
            var settings = init?["result"]?["capabilities"]?["extensions"]?[FilesExtension];
            var file = new JsonObject { ["id"] = "f1", ["name"] = "mcp-test-files.txt", ["mimeType"] = "text/plain", ["size"] = 12 };
            var (status, message) = await RpcAsync("/mcp/editor", "tools/call", new JsonObject { ["name"] = "add_media_file", ["arguments"] = new JsonObject { ["file"] = file } }, _access);
            var code = message?["error"]?["code"]?.GetValue<int>();
            return (settings?["upload"] is not null && code == -32021, $"maxInlineBytes {settings?["maxInlineBytes"]}, error {code}", status);
        });
    }

    private const string FilesExtension = "io.modelcontextprotocol/files";

    private async Task EditorWritesAsync()
    {
        const string G = "Editor endpoint: drafts";
        await StepAsync(G, "upload_media refuses an image without alt", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "upload_media", new JsonObject { ["fileName"] = "mcp-test.png", ["contentBase64"] = TestImage }, _access);
            return (isError && text.Contains("Describe the image", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "upload_media with alt", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "upload_media", new JsonObject { ["fileName"] = "mcp-test.png", ["contentBase64"] = TestImage, ["alt"] = "A grey test rectangle" }, _access);
            return (!isError && text.Contains("![A grey test rectangle](/media/", StringComparison.Ordinal), Regex.Match(text, "\"path\":\"([^\"]+)\"").Groups[1].Value, status);
        });
        string? uploadUrl = null;
        string? uploadAuthorization = null;
        await StepAsync(G, "create_media_upload", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "create_media_upload", new JsonObject { ["fileName"] = "mcp-test-upload.png", ["alt"] = "A grey test rectangle" }, _access);
            uploadUrl = Value(text, "url");
            uploadAuthorization = Value(text, "authorization");
            return (!isError && uploadUrl is not null && uploadAuthorization?.StartsWith("Upload ", StringComparison.Ordinal) == true, uploadUrl ?? First(text), status);
        });
        await StepAsync(G, "PUT to the upload address stores the file", async () =>
        {
            var (status, text) = await UploadAsync(uploadUrl, uploadAuthorization);
            return (status == 201 && text.Contains("![A grey test rectangle](/media/", StringComparison.Ordinal), Value(text, "path") ?? First(text), status);
        });
        await StepAsync(G, "the upload address works once", async () =>
        {
            var (status, text) = await UploadAsync(uploadUrl, uploadAuthorization);
            return (status == 401 && text.Contains("was used already", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "create_item refuses a post without a date", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "create_item", new JsonObject { ["markdown"] = "---\ntitle: No date\nslug: mcp-test-no-date\n---\n\nText.\n" }, _access);
            return (isError && text.Contains("needs a date", StringComparison.Ordinal), First(text), status);
        });

        var (path, version) = await EnsureItemAsync(G, "mcp-test-draft", "MCP test draft");
        if (path is null)
        {
            return;
        }

        string? newVersion = null;
        await StepAsync(G, "update_item at the version read; the status stays", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post("MCP test draft", "mcp-test-draft", "status: published\n", $"Updated {DateTime.UtcNow:O}.") }, _access);
            newVersion = Value(text, "version");
            var itemStatus = Value(text, "status");
            return (!isError && itemStatus is "draft" or "archived", $"status {itemStatus}", status);
        });
        await StepAsync(G, "update_item at an old version is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post("MCP test draft", "mcp-test-draft") }, _access);
            return (isError && text.Contains("Someone saved", StringComparison.Ordinal), First(text), status);
        });

        // edit_item (T-0197): exact replacements, at the version read or rebased onto a newer one.
        await StepAsync(G, "edit_item replaces text at the version read", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "edit_item", new JsonObject { ["path"] = path, ["version"] = newVersion, ["edits"] = Edits(("Updated ", "Edited ")) }, _access);
            var edited = Value(text, "version");
            var ok = !isError && edited is not null && Value(text, "diff")?.Contains("+ Edited ", StringComparison.Ordinal) == true && text.Contains("\"rebased\":false", StringComparison.Ordinal);
            newVersion = edited ?? newVersion;
            return (ok, ok ? "rebased: false" : First(text), status);
        });
        await StepAsync(G, "edit_item at an old version is rebased when its text is still there", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "edit_item", new JsonObject { ["path"] = path, ["version"] = version, ["edits"] = Edits(("Edited ", "Edited again ")) }, _access);
            return (!isError && text.Contains("\"rebased\":true", StringComparison.Ordinal), isError ? First(text) : "rebased: true", status);
        });
        await StepAsync(G, "edit_item refuses an old_text that isn't in the file", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "edit_item", new JsonObject { ["path"] = path, ["version"] = version, ["edits"] = Edits(("Not in the post at all.", "x")) }, _access);
            return (isError && text.Contains("isn't in the file", StringComparison.Ordinal) && text.Contains("get_item again", StringComparison.Ordinal), First(text), status);
        });
    }

    // edit_item's edits, as JSON.
    private static JsonArray Edits(params (string Old, string New)[] edits) =>
        [.. edits.Select(e => (JsonNode)new JsonObject { ["old_text"] = e.Old, ["new_text"] = e.New })];

    private async Task DraftsOnlyAsync()
    {
        const string G = "Editor endpoint: drafts only";
        await StepAsync(G, "set_status is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = "posts/mcp-test-draft.md", ["version"] = "x", ["status"] = "published" }, _access);
            return (isError && text.Contains("drafts only", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "update_item on a published post is refused", async () =>
        {
            var (_, _, list) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["status"] = "published", ["limit"] = 1 }, _access, record: false);
            var path = Regex.Match(list, "\"path\":\"([^\"]+)\"").Groups[1].Value;
            var (_, _, item) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access, record: false);
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = Value(item, "version"), ["markdown"] = Value(item, "markdown") }, _access);
            return (isError && text.Contains("drafts only", StringComparison.Ordinal), path, status);
        });
        await StepAsync(G, "discard_changes is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "discard_changes", new JsonObject { ["path"] = "posts/mcp-test-draft.md", ["version"] = "x" }, _access);
            return (isError && text.Contains("drafts only", StringComparison.Ordinal), First(text), status);
        });
    }

    private async Task EditsOnlyAsync()
    {
        const string G = "Editor endpoint: drafts and edits";
        await StepAsync(G, "set_status is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = "posts/mcp-test-draft.md", ["version"] = "x", ["status"] = "published" }, _access);
            return (isError && text.Contains("edit but not publish", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "publish_changes is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "publish_changes", new JsonObject { ["path"] = "posts/mcp-test-draft.md", ["version"] = "x" }, _access);
            return (isError && text.Contains("edit but not publish", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "schedule_changes is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "schedule_changes", new JsonObject { ["path"] = "posts/mcp-test-draft.md", ["version"] = "x", ["at"] = "2099-01-01T08:00:00Z" }, _access);
            return (isError && text.Contains("edit but not publish", StringComparison.Ordinal), First(text), status);
        });

        // Allowed edits: refused for having no pending changes, or at a version that can't be
        // theirs, so nothing is discarded; never for the grant (ADR 0013).
        await StepAsync(G, "discard_changes passes the permission check", async () =>
        {
            var (_, _, list) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["status"] = "published", ["limit"] = 1 }, _access, record: false);
            var path = Regex.Match(list, "\"path\":\"([^\"]+)\"").Groups[1].Value;
            if (path.Length == 0)
            {
                return (false, "no published post to try", null);
            }

            var (status, isError, text) = await ToolAsync("/mcp/editor", "discard_changes", new JsonObject { ["path"] = path, ["version"] = "\"0x8D000000000000\"" }, _access);
            return (isError && (text.Contains("no pending changes", StringComparison.Ordinal) || text.Contains("Someone saved", StringComparison.Ordinal)), $"{path}: {First(text)}", status);
        });

        // A stale version: the permission check passes and the save stops at the version, so a
        // published post is never written. Only the version conflict passes: any other error (no
        // published post, not signed in, a refusal in new words) fails the step (F-0252).
        await StepAsync(G, "update_item on a published post passes the permission check", async () =>
        {
            var (_, _, list) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["status"] = "published", ["limit"] = 1 }, _access, record: false);
            var path = Regex.Match(list, "\"path\":\"([^\"]+)\"").Groups[1].Value;
            if (path.Length == 0)
            {
                return (false, "no published post to try", null);
            }

            var (_, _, item) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access, record: false);
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = "\"0x8D000000000000\"", ["markdown"] = Value(item, "markdown") }, _access);
            return (isError && text.Contains("Someone saved", StringComparison.Ordinal), $"{path}: {First(text)}", status);
        });
    }

    private const string PublishGroup = "Editor endpoint: publishing";
    private const string CycleSlug = "mcp-test-cycle";
    private const string CycleTitle = "MCP test cycle";

    private async Task PublishCycleAsync()
    {
        var (path, version) = await EnsureItemAsync(PublishGroup, CycleSlug, CycleTitle);
        if (path is null)
        {
            return;
        }

        // Each step takes the version from the one before: one lost answer (a timeout after the
        // save) and every later step fails at the version, so the archive at the end never
        // happens. Whatever happened, the post ends archived under its own slug (F-0252).
        var archived = false;
        try
        {
            archived = await PublishCycleStepsAsync(path, version);
        }
        finally
        {
            if (!archived)
            {
                await ArchiveCyclePostAsync(path);
            }
        }
    }

    // Archives the cycle's post at its current version, with its slug put back if a step renamed
    // it; not recorded as a step. A site out of reach leaves it to the editor in /admin.
    private async Task ArchiveCyclePostAsync(string path)
    {
        try
        {
            var (_, _, item) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access, record: false);
            var version = Value(item, "version");
            if (Value(item, "markdown") is { } markdown && !markdown.Contains($"\nslug: {CycleSlug}\n", StringComparison.Ordinal))
            {
                var (_, _, renamed) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post(CycleTitle, CycleSlug) }, _access, record: false);
                version = Value(renamed, "version") ?? version;
            }

            var (_, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "archived" }, _access, record: false);
            Console.WriteLine(isError
                ? $"  The clean-up couldn't archive {path} ({First(text)}): archive it in /admin."
                : $"  The clean-up archived {path}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Console.WriteLine($"  The clean-up couldn't reach the site ({ex.Message}): archive {path} in /admin.");
        }
    }

    // The publishing cycle; true once its post is archived.
    private async Task<bool> PublishCycleStepsAsync(string path, string? version)
    {
        const string G = PublishGroup;
        const string Slug = CycleSlug;
        var archived = false;
        var stale = version;
        await StepAsync(G, "Back to draft before the cycle", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "draft" }, _access);
            version = Value(text, "version") ?? version;
            return (!isError, Value(text, "status") ?? First(text), status);
        });
        await StepAsync(G, "set_status at an old version is refused", async () =>
        {
            // A post made for this run is a draft already, so going back to draft saved nothing and
            // its version is still the current one (F-0174): send one that can't be (F-0207).
            var old = stale == version ? "\"0x8D000000000000\"" : stale;
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = old, ["status"] = "draft" }, _access);
            return (isError && text.Contains("Someone saved", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "scheduled needs a publish time", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "scheduled" }, _access);
            return (isError && text.Contains("needs a publish time", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "scheduled in the past is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "scheduled", ["publishAt"] = "2020-01-01T00:00:00Z" }, _access);
            return (isError && text.Contains("in the past", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "scheduled for 2099", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "scheduled", ["publishAt"] = "2099-01-01T09:00:00Z" }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && Value(text, "status") == "scheduled", Value(text, "status") ?? First(text), status);
        });
        await PageAsync(G, "A scheduled post isn't public", "/blog/" + Slug, 404);
        string? url = null;
        await StepAsync(G, "published", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "published" }, _access);
            version = Value(text, "version") ?? version;
            url = Value(text, "url");
            return (!isError && url is not null, url ?? First(text), status);
        });
        await PageAsync(G, "The published post is public", "/blog/" + Slug, 200);
        await StepAsync(G, "The feed has it", async () =>
        {
            var watch = Stopwatch.StartNew();
            using var response = await _http.GetAsync(new Uri(Base + "/feed.xml"));
            var body = await response.Content.ReadAsStringAsync();
            return (response.IsSuccessStatusCode && body.Contains("MCP test cycle", StringComparison.Ordinal), $"{body.Length} characters", (int)response.StatusCode);
        });
        // A public post's changes wait until publish_changes (ADR 0013).
        await StepAsync(G, "update_item renames the Slug of a public post, pending", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post("MCP test cycle", Slug + "-renamed") }, _access);
            version = Value(text, "version") ?? version;
            var pending = text.Contains("\"pendingChanges\":true", StringComparison.Ordinal);
            return (!isError && pending && Value(text, "url")?.EndsWith("/" + Slug, StringComparison.Ordinal) == true, $"{Value(text, "url") ?? First(text)}{(pending ? ", pending" : "")}", status);
        });
        await PageAsync(G, "The public post keeps its address until the changes are published", "/blog/" + Slug, 200);
        await StepAsync(G, "get_item gives the pending changes", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access);
            var ok = !isError && text.Contains("\"pendingChanges\":true", StringComparison.Ordinal) && Value(text, "version") == version
                && Value(text, "markdown")?.Contains($"\nslug: {Slug}-renamed\n", StringComparison.Ordinal) == true;
            return (ok, ok ? "the renamed slug, at the changes' version" : First(text), status);
        });
        // T-0233: the published version beside the changes, the changes against it, and their saves.
        await StepAsync(G, "get_item published: true gives the published Slug", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path, ["published"] = true }, _access);
            var ok = !isError && Value(text, "markdown")?.Contains($"\nslug: {Slug}\n", StringComparison.Ordinal) == true && Value(text, "version") != version;
            return (ok, ok ? "the published slug, at its own version" : First(text), status);
        });
        await StepAsync(G, "get_version_diff from published shows the renamed Slug", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "get_version_diff", new JsonObject { ["path"] = path, ["from"] = "published" }, _access);
            var ok = !isError && text.Contains($"+ slug: {Slug}-renamed", StringComparison.Ordinal) && text.Contains($"- slug: {Slug}", StringComparison.Ordinal);
            return (ok, ok ? "- the published slug, + the renamed one" : First(text), status);
        });
        await StepAsync(G, "list_versions changes: true lists the changes' saves", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_versions", new JsonObject { ["path"] = path, ["changes"] = true }, _access);
            var saves = isError ? 0 : JsonNode.Parse(text)?.AsArray().Count ?? 0;
            return (!isError && saves >= 1, $"{saves} saves", status);
        });
        // T-0235: the changes scheduled for tomorrow, then the time taken off again.
        await StepAsync(G, "schedule_changes schedules the changes", async () =>
        {
            var at = DateTimeOffset.UtcNow.AddDays(1).ToString("yyyy-MM-dd'T'HH:mm:00'Z'", CultureInfo.InvariantCulture);
            var (status, isError, text) = await ToolAsync("/mcp/editor", "schedule_changes", new JsonObject { ["path"] = path, ["version"] = version, ["at"] = at }, _access);
            version = Value(text, "version") ?? version;
            var (_, _, item) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = path }, _access, record: false);
            var ok = !isError && Value(item, "note")?.Contains("scheduled to go public at " + at, StringComparison.Ordinal) == true;
            return (ok, ok ? $"at {at}" : First(isError ? text : item), status);
        });
        await StepAsync(G, "schedule_changes takes the time off", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "schedule_changes", new JsonObject { ["path"] = path, ["version"] = version, ["at"] = "" }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && text.Contains("\"pendingChanges\":true", StringComparison.Ordinal), isError ? First(text) : "the changes wait again", status);
        });
        await StepAsync(G, "publish_changes at an old version is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "publish_changes", new JsonObject { ["path"] = path, ["version"] = "\"0x8D000000000000\"" }, _access);
            return (isError && text.Contains("Someone saved", StringComparison.Ordinal), First(text), status);
        });
        await StepAsync(G, "publish_changes publishes the new Slug", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "publish_changes", new JsonObject { ["path"] = path, ["version"] = version }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && Value(text, "url")?.EndsWith(Slug + "-renamed", StringComparison.Ordinal) == true, Value(text, "url") ?? First(text), status);
        });
        await PageAsync(G, "The old address redirects", "/blog/" + Slug, 301);
        await StepAsync(G, "The Slug changes back, pending", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post("MCP test cycle", Slug) }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && text.Contains("\"pendingChanges\":true", StringComparison.Ordinal), Value(text, "url") ?? First(text), status);
        });
        await StepAsync(G, "discard_changes keeps the public post", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "discard_changes", new JsonObject { ["path"] = path, ["version"] = version }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && Value(text, "url")?.EndsWith(Slug + "-renamed", StringComparison.Ordinal) == true, Value(text, "url") ?? First(text), status);
        });
        await StepAsync(G, "The Slug changes back, published", async () =>
        {
            var (_, _, saved) = await ToolAsync("/mcp/editor", "update_item", new JsonObject { ["path"] = path, ["version"] = version, ["markdown"] = Post("MCP test cycle", Slug) }, _access, record: false);
            version = Value(saved, "version") ?? version;
            var (status, isError, text) = await ToolAsync("/mcp/editor", "publish_changes", new JsonObject { ["path"] = path, ["version"] = version }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && Value(text, "url")?.EndsWith("/" + Slug, StringComparison.Ordinal) == true, Value(text, "url") ?? First(text), status);
        });
        await StepAsync(G, "draft again", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "draft" }, _access);
            version = Value(text, "version") ?? version;
            return (!isError && Value(text, "status") == "draft", Value(text, "status") ?? First(text), status);
        });
        await PageAsync(G, "A draft isn't public", "/blog/" + Slug, 404);
        await StepAsync(G, "archived (the test leaves nothing public)", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = path, ["version"] = version, ["status"] = "archived" }, _access);
            archived = !isError && Value(text, "status") == "archived";
            return (archived, Value(text, "status") ?? First(text), status);
        });
        await StepAsync(G, "list_items shows it under archived", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["status"] = "archived", ["query"] = Slug }, _access);
            return (!isError && text.Contains(path, StringComparison.Ordinal), path, status);
        });
        return archived;
    }

    // Comments (ADR 0011): only an app allowed to publish may list or moderate them (reading them is
    // for moderating). With publishing, the list marks what visitors wrote (visitorWritten, below a
    // note), and a whole cycle runs on a published post that takes comments: a visitor's comment
    // through the public endpoints (form token, minimum time, proof of work), approved, an edit
    // rejected, another approved, then deleted, with the post page checked at each step.
    private async Task CommentsAsync()
    {
        const string G = "Editor endpoint: comments";
        if (options.Consent != "publish")
        {
            foreach (var tool in new[] { "list_comments", "moderate_comment", "delete_comment" })
            {
                await StepAsync(G, $"{tool} needs publishing", async () =>
                {
                    var arguments = tool == "list_comments" ? new JsonObject() : new JsonObject { ["post"] = "posts/mcp-test-none.md", ["id"] = "none" };
                    if (tool == "moderate_comment")
                    {
                        arguments["decision"] = "approve";
                    }

                    var (status, isError, text) = await ToolAsync("/mcp/editor", tool, arguments, _access);
                    return (isError && text.Contains("needs an app allowed to publish", StringComparison.Ordinal), First(text), status);
                });
            }

            return;
        }

        await StepAsync(G, "list_comments (waiting), with the note on visitors' text", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_comments", new JsonObject { ["limit"] = 50 }, _access);
            var noted = Regex.IsMatch(text, "\"note\"\\s*:\\s*\"Each comment");
            return (!isError && noted && Regex.IsMatch(text, "\"total\":\\d+"), $"{Regex.Match(text, "\"total\":(\\d+)").Groups[1].Value} waiting{(noted ? "" : ", no note")}", status);
        });
        await StepAsync(G, "list_comments refuses an unknown status", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "list_comments", new JsonObject { ["status"] = "spam" }, _access);
            return (isError && text.Contains("status is", StringComparison.Ordinal), First(text), status);
        });

        await StepAsync(G, "moderate_comment of an unknown comment is refused", async () =>
        {
            var (status, isError, text) = await ToolAsync("/mcp/editor", "moderate_comment", new JsonObject { ["post"] = "posts/mcp-test-none.md", ["id"] = "none", ["decision"] = "approve", ["version"] = "0000000000000000" }, _access);
            return (isError && text.Contains("No such comment", StringComparison.Ordinal), First(text), status);
        });

        // A published post that takes comments.
        string? path = null, slug = null, formToken = null;
        var (_, _, list) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["kind"] = "post", ["status"] = "published", ["limit"] = 20 }, _access, record: false);
        foreach (Match m in Regex.Matches(list, "\"path\":\"([^\"]+)\"[^}]*\"slug\":\"([^\"]+)\""))
        {
            var (_, form) = await GetJsonAsync("/visitor/comments/form?post=" + Uri.EscapeDataString(m.Groups[2].Value));
            if (form?["open"]?.GetValue<bool>() == true)
            {
                (path, slug, formToken) = (m.Groups[1].Value, m.Groups[2].Value, form["token"]?.GetValue<string>());
                break;
            }
        }

        if (slug is null)
        {
            Add(G, "The comment cycle", true, "skipped: no published post takes comments (Site settings: Comments)", 0, null);
            return;
        }

        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string? id = null, token = null;

        // The form's minimum time: a comment sent sooner is refused as a bot's.
        await Task.Delay(TimeSpan.FromSeconds(3.2));
        await StepAsync(G, "A visitor's comment (public endpoint, proof of work) waits", async () =>
        {
            var body = new JsonObject
            {
                ["post"] = slug,
                ["name"] = "MCP test",
                ["text"] = $"MCP test comment {stamp}: a < b & c, see https://example.com/?a=1&b=2",
                ["formToken"] = formToken,
                ["website"] = "",
                ["proof"] = await SolveAsync("comment"),
            };
            var (status, json) = await VisitorAsync(HttpMethod.Post, "/visitor/comments", body, null);
            id = json?["id"]?.GetValue<string>();
            token = json?["token"]?.GetValue<string>();
            return (status == 200 && json?["status"]?.GetValue<string>() == "pending" && token is not null, $"{slug}: {json?["status"] ?? json?["error"]}", status);
        });
        if (id is null)
        {
            return;
        }

        // Once it exists, the comment goes at the end even when the cycle stops halfway, so an
        // approved test comment isn't left public (F-0228).
        var deleted = false;
        try
        {
            await StepAsync(G, "list_comments shows it waiting, its name and text under visitorWritten", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "list_comments", new JsonObject { ["post"] = path }, _access);
                var comment = ((JsonNode.Parse(text) as JsonObject)?["comments"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(c => c["id"]?.GetValue<string>() == id);
                var marked = comment?["visitorWritten"]?["name"]?.GetValue<string>() == "MCP test"
                    && comment["visitorWritten"]?["text"]?.GetValue<string>()?.Contains(stamp, StringComparison.Ordinal) == true
                    && comment["text"] is null;
                return (!isError && marked, comment is null ? "not listed" : marked ? path! : "not under visitorWritten", status);
            });
            await PostShowsAsync(G, "A waiting comment isn't on the post", slug, stamp, false);
            await StepAsync(G, "moderate_comment won't approve without the version read", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "moderate_comment", new JsonObject { ["post"] = path, ["id"] = id, ["decision"] = "approve" }, _access);
                return (isError && text.Contains("pass the comment's version", StringComparison.Ordinal), First(text), status);
            });
            await ModerateAsync(G, "moderate_comment approves it", path!, id, "approve", "Approved.");
            await StepAsync(G, "Approving again: nothing waits", async () =>
            {
                var version = await VersionOfAsync(path!, id);
                var (status, isError, text) = await ToolAsync("/mcp/editor", "moderate_comment", new JsonObject { ["post"] = path, ["id"] = id, ["decision"] = "approve", ["version"] = version }, _access);
                return (isError && text.Contains("Nothing waits", StringComparison.Ordinal), First(text), status);
            });
            await PostShowsAsync(G, "The post shows it, as escaped text", slug, $"MCP test comment {stamp}: a &lt; b &amp; c", true);
            await StepAsync(G, "Its link is marked rel=\"ugc nofollow noopener\"", async () =>
            {
                using var response = await _http.GetAsync(new Uri(Base + "/blog/" + slug));
                var html = await response.Content.ReadAsStringAsync();
                var ok = html.Contains("<a href=\"https://example.com/?a=1&amp;b=2\" rel=\"ugc nofollow noopener\">", StringComparison.Ordinal);
                return (ok, ok ? "found" : "no such link", (int)response.StatusCode);
            });

            await EditAsync(G, "The visitor edits it: the edit waits", slug, id, token, $"MCP test edit {stamp}, to reject");
            await PostShowsAsync(G, "The post keeps the approved text while the edit waits", slug, $"MCP test edit {stamp}", false);
            await ModerateAsync(G, "moderate_comment rejects the edit", path!, id, "reject", "Rejected.");
            await PostShowsAsync(G, "The post still shows the approved text", slug, $"MCP test comment {stamp}", true);
            var before = await VersionOfAsync(path!, id);
            await EditAsync(G, "The visitor edits it again", slug, id, token, $"MCP test edit {stamp}, to approve");
            await StepAsync(G, "moderate_comment refuses a version read before the edit", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "moderate_comment", new JsonObject { ["post"] = path, ["id"] = id, ["decision"] = "approve", ["version"] = before }, _access);
                return (isError && text.Contains("changed since you read it", StringComparison.Ordinal), First(text), status);
            });
            await ModerateAsync(G, "moderate_comment approves the edit", path!, id, "approve", "Approved.");
            await PostShowsAsync(G, "The post shows the edit", slug, $"MCP test edit {stamp}, to approve", true);

            await StepAsync(G, "delete_comment", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "delete_comment", new JsonObject { ["post"] = path, ["id"] = id }, _access);
                deleted = !isError && text.Contains("Deleted.", StringComparison.Ordinal);
                return (deleted, First(text), status);
            });
            await PostShowsAsync(G, "The post no longer shows it", slug, stamp, false);
            await StepAsync(G, "The visitor's token finds nothing", async () =>
            {
                var (status, json) = await VisitorAsync(HttpMethod.Get, $"/visitor/comments/{id}?post={Uri.EscapeDataString(slug)}", null, token);
                return (status == 404, $"{json?["error"]}", status);
            });
        }
        finally
        {
            if (!deleted)
            {
                try
                {
                    await ToolAsync("/mcp/editor", "delete_comment", new JsonObject { ["post"] = path, ["id"] = id }, _access, record: false);
                }
                catch (HttpRequestException)
                {
                    // The site is out of reach: the comment stays under Comments in /admin.
                }
            }
        }
    }

    // A decision on the comment as list_comments shows it now, with its version.
    private async Task ModerateAsync(string group, string name, string path, string id, string decision, string expected) =>
        await StepAsync(group, name, async () =>
        {
            var version = await VersionOfAsync(path, id);
            var (status, isError, text) = await ToolAsync("/mcp/editor", "moderate_comment", new JsonObject { ["post"] = path, ["id"] = id, ["decision"] = decision, ["version"] = version }, _access);
            return (!isError && text.Contains(expected, StringComparison.Ordinal), First(text), status);
        });

    // A comment's version, as list_comments gives it; null when it isn't listed.
    private async Task<string?> VersionOfAsync(string path, string id)
    {
        var (_, _, text) = await ToolAsync("/mcp/editor", "list_comments", new JsonObject { ["post"] = path, ["status"] = "all", ["limit"] = 200 }, _access, record: false);
        var comments = (JsonNode.Parse(text) as JsonObject)?["comments"] as JsonArray;
        return comments?.OfType<JsonObject>().FirstOrDefault(c => c["id"]?.GetValue<string>() == id)?["version"]?.GetValue<string>();
    }

    // A visitor's edit of their own comment: its token in the header, a fresh proof of work.
    private async Task EditAsync(string group, string name, string slug, string id, string? token, string text) =>
        await StepAsync(group, name, async () =>
        {
            var body = new JsonObject { ["text"] = text, ["proof"] = await SolveAsync("comment") };
            var (status, json) = await VisitorAsync(HttpMethod.Put, $"/visitor/comments/{id}?post={Uri.EscapeDataString(slug)}", body, token);
            return (status == 200 && json?["pendingText"]?.GetValue<string>() == text, $"{json?["status"] ?? json?["error"]}", status);
        });

    // Whether the post page shows a text, waiting up to 15 seconds for the change to reach it.
    private async Task PostShowsAsync(string group, string name, string slug, string text, bool expected) =>
        await StepAsync(group, name, async () =>
        {
            var watch = Stopwatch.StartNew();
            while (true)
            {
                var call = Stopwatch.StartNew();
                using var response = await _http.GetAsync(new Uri(Base + "/blog/" + slug));
                var shows = (await response.Content.ReadAsStringAsync()).Contains(text, StringComparison.Ordinal);
                _lastCallMs = call.Elapsed.TotalMilliseconds;
                if (shows == expected || watch.Elapsed > TimeSpan.FromSeconds(15))
                {
                    return (shows == expected, $"{(shows ? "shown" : "not shown")} after {watch.Elapsed.TotalSeconds:0.0} s", (int)response.StatusCode);
                }

                await Task.Delay(TimeSpan.FromSeconds(1));
            }
        });

    // Solves a proof-of-work challenge as the site's script does (ADR 0011): PBKDF2-SHA-256 keys
    // of each number with the salt, at the challenge's iterations, since T-0188 (F-0267).
    private async Task<string> SolveAsync(string purpose)
    {
        using var response = await _http.GetAsync(new Uri($"{Base}/visitor/challenge?for={purpose}"));
        var challenge = await ReadJsonAsync(response) ?? throw new InvalidOperationException($"No challenge: HTTP {(int)response.StatusCode}.");
        if (challenge["algorithm"]?.GetValue<string>() is { } algorithm && algorithm != "PBKDF2/SHA-256")
        {
            throw new InvalidOperationException($"The site's proof of work is {algorithm}, which this runner doesn't solve.");
        }

        var salt = Encoding.UTF8.GetBytes(challenge["salt"]!.GetValue<string>());
        var hash = challenge["challenge"]!.GetValue<string>();
        var max = challenge["maxNumber"]!.GetValue<int>();
        var iterations = challenge["cost"]!.GetValue<int>();
        for (var number = 0; number <= max; number++)
        {
            var key = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(number.ToString(CultureInfo.InvariantCulture)), salt, iterations, HashAlgorithmName.SHA256, 32);
            if (Convert.ToHexStringLower(key) == hash)
            {
                return $"{number}:{challenge["signature"]!.GetValue<string>()}";
            }
        }

        throw new InvalidOperationException("No answer to the challenge.");
    }

    // A call to the visitors' endpoints, with a comment's token when given.
    private async Task<(int Status, JsonNode? Json)> VisitorAsync(HttpMethod method, string path, JsonObject? body, string? token)
    {
        using var request = new HttpRequestMessage(method, new Uri(Base + path));
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Comment " + token);
        }

        var watch = Stopwatch.StartNew();
        using var response = await _http.SendAsync(request);
        _lastCallMs = watch.Elapsed.TotalMilliseconds;
        return ((int)response.StatusCode, await ReadJsonAsync(response));
    }

    // The token tests end the grant: refresh rotates the refresh token; the old one again within a
    // minute is a client's retry, answered once (T-0122, RefreshGrace); the old one a second time
    // revokes the grant, and then the access token stops working.
    private async Task LifecycleAsync()
    {
        const string G = "Tokens";
        var cache = ReadCache();
        var old = cache.RefreshToken;
        string? next = null;
        await StepAsync(G, "Refresh gives a new refresh token", async () =>
        {
            var (status, json) = await RefreshAsync(old);
            next = json?["refresh_token"]?.GetValue<string>();
            _access = json?["access_token"]?.GetValue<string>() ?? _access;
            return (status == 200 && next is not null && next != old, "rotated", status);
        });
        string? retried = null;
        await StepAsync(G, "The old refresh token within a minute is a retry, answered once", async () =>
        {
            var (status, json) = await RefreshAsync(old);
            retried = json?["refresh_token"]?.GetValue<string>();
            return (status == 200 && retried is not null && retried != old && retried != next, "a new pair", status);
        });
        await StepAsync(G, "The old refresh token a second time is refused", async () =>
        {
            var (status, json) = await RefreshAsync(old);
            return (status == 400 && json?["error"]?.GetValue<string>() == "invalid_grant", $"{json?["error"]}", status);
        });
        await StepAsync(G, "…and ends the grant: the newest one is refused too", async () =>
        {
            var (status, json) = await RefreshAsync(retried);
            return (status == 400, $"{json?["error"]}", status);
        });
        await StepAsync(G, "The access token stops working", async () =>
        {
            using var response = await PostRpcRawAsync("/mcp/editor", "initialize", Initialize(), _access);
            return ((int)response.StatusCode == 401, "401 after the grant ended", (int)response.StatusCode);
        });
        SaveCache(cache with { RefreshToken = null });
    }

    // A test post at a fixed slug, so runs don't pile them up: created the first time, then read.
    private async Task<(string? Path, string? Version)> EnsureItemAsync(string group, string slug, string title)
    {
        string? path = null, version = null;
        var (_, _, found) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["query"] = slug, ["limit"] = 200 }, _access, record: false);
        var (_, _, archived) = await ToolAsync("/mcp/editor", "list_items", new JsonObject { ["query"] = slug, ["status"] = "archived" }, _access, record: false);
        var existing = Regex.Matches(found + archived, "\"path\":\"([^\"]+)\"[^}]*\"slug\":\"([^\"]+)\"")
            .FirstOrDefault(m => m.Groups[2].Value == slug)?.Groups[1].Value;
        if (existing is null)
        {
            await StepAsync(group, "create_item saves a draft despite status: published", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "create_item", new JsonObject { ["markdown"] = Post(title, slug, "status: published\n") }, _access);
                path = Value(text, "path");
                version = Value(text, "version");
                return (!isError && Value(text, "status") == "draft", $"{path}: {Value(text, "status") ?? First(text)}", status);
            });
        }
        else
        {
            await StepAsync(group, "get_item of the test post from an earlier run", async () =>
            {
                var (status, isError, text) = await ToolAsync("/mcp/editor", "get_item", new JsonObject { ["path"] = existing }, _access);
                path = existing;
                version = Value(text, "version");
                return (!isError && version is not null, existing, status);
            });
        }

        return (path, version);
    }

    private async Task PageAsync(string group, string name, string path, int expected) =>
        await StepAsync(group, name, async () =>
        {
            using var response = await _http.GetAsync(new Uri(Base + path));
            return ((int)response.StatusCode == expected, $"{path}: {(int)response.StatusCode}", (int)response.StatusCode);
        });

    // Signs in: the cached grant when it allows what the run needs; otherwise a new consent.
    private async Task<bool> SignInAsync()
    {
        var cache = ReadCache();
        if (cache.RefreshToken is not null)
        {
            var (status, json) = await RefreshAsync(cache.RefreshToken);
            if (status == 200)
            {
                _access = json!["access_token"]!.GetValue<string>();
                SaveCache(cache with { RefreshToken = json["refresh_token"]!.GetValue<string>() });
                var allows = await ProbeAsync();
                if (allows == options.Consent)
                {
                    Add("Sign-in", "The cached grant", true, $"allows {Describe(allows)}", 0, 200);
                    return true;
                }

                Console.WriteLine($"\nThe cached grant allows {Describe(allows)}, and this run needs {Describe(options.Consent)}: revoking it.");
                using var form = new FormUrlEncodedContent([new("token", ReadCache().RefreshToken!), new("client_id", cache.ClientId!)]);
                using var _ = await _http.PostAsync(new Uri(Base + "/oauth/revoke"), form);
                SaveCache(ReadCache() with { RefreshToken = null });
            }
            else
            {
                Console.WriteLine("\nThe cached grant is gone (revoked, expired, or ended by a test): a new consent is needed.");
                SaveCache(cache with { RefreshToken = null });
            }
        }

        return await ConsentAsync();
    }

    private async Task<bool> ConsentAsync()
    {
        var cache = ReadCache();
        var clientId = cache.ClientId;
        if (clientId is null)
        {
            using var registered = await _http.PostAsJsonAsync(new Uri(Base + "/oauth/register"), new { client_name = "Weesite MCP test", redirect_uris = new[] { "http://127.0.0.1/callback" } });
            clientId = (await ReadJsonAsync(registered))?["client_id"]?.GetValue<string>();
            if (clientId is null)
            {
                Add("Sign-in", "Registration", false, $"HTTP {(int)registered.StatusCode}", 0, (int)registered.StatusCode);
                return false;
            }

            SaveCache(cache with { ClientId = clientId });
        }

        var port = FreePort();
        var redirect = $"http://127.0.0.1:{port}/callback";
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var state = Base64Url(RandomNumberGenerator.GetBytes(12));
        var url = $"{Base}/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(clientId)}&redirect_uri={Uri.EscapeDataString(redirect)}"
            + $"&state={state}&code_challenge={challenge}&code_challenge_method=S256&resource={Uri.EscapeDataString(Base + "/mcp/editor")}";
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();

        // The runner can't answer "ask me first", which is ticked by default with publishing.
        var choice = options.Consent == "publish"
            ? $"\"{Describe(options.Consent)}\", untick \"Ask me in the app before anything is published\""
            : $"\"{Describe(options.Consent)}\"";
        Console.WriteLine($"\nCONSENT NEEDED: open this address, sign in as an editor, choose {choice}, then Allow:\n\n  {url}\n");
        if (options.Open)
        {
            TryOpen(url);
        }

        var watch = Stopwatch.StartNew();
        var contextTask = listener.GetContextAsync();
        if (await Task.WhenAny(contextTask, Task.Delay(TimeSpan.FromMinutes(10))) != contextTask)
        {
            Add("Sign-in", "Consent in the browser", false, "no answer within 10 minutes", watch.Elapsed.TotalMilliseconds, null);
            return false;
        }

        var context = await contextTask;
        var query = System.Web.HttpUtility.ParseQueryString(context.Request.Url!.Query);
        var page = Encoding.UTF8.GetBytes("<!doctype html><title>Weesite MCP test</title><p>Done. You can close this tab and go back to the test.</p>");
        context.Response.ContentType = "text/html; charset=utf-8";
        await context.Response.OutputStream.WriteAsync(page);
        context.Response.Close();

        if (query["error"] is { } error)
        {
            Add("Sign-in", "Consent in the browser", false, $"the app got error={error} (declined?)", watch.Elapsed.TotalMilliseconds, null);
            return false;
        }

        var stateOk = query["state"] == state && query["iss"] == Base;
        using var exchange = new FormUrlEncodedContent([
            new("grant_type", "authorization_code"), new("code", query["code"] ?? ""), new("client_id", clientId),
            new("redirect_uri", redirect), new("code_verifier", verifier), new("resource", Base + "/mcp/editor"),
        ]);
        var timer = Stopwatch.StartNew();
        using var response = await _http.PostAsync(new Uri(Base + "/oauth/token"), exchange);
        var json = await ReadJsonAsync(response);
        Add("Sign-in", "The code is exchanged for tokens (state and iss checked)", response.IsSuccessStatusCode && stateOk, stateOk ? "tokens issued" : "state or iss didn't match", timer.Elapsed.TotalMilliseconds, (int)response.StatusCode);
        if (!response.IsSuccessStatusCode)
        {
            return false;
        }

        _access = json!["access_token"]!.GetValue<string>();
        SaveCache(ReadCache() with { RefreshToken = json["refresh_token"]!.GetValue<string>() });
        var allows = await ProbeAsync();
        var matches = allows == options.Consent;
        Add("Sign-in", "The consent matches the run", matches, $"the grant allows {Describe(allows)}", 0, 200);
        if (!matches)
        {
            Console.WriteLine($"\nYou chose {Describe(allows)}; this run needs {Describe(options.Consent)}. Run it again and choose that option.");
        }

        return matches;
    }

    // Which consent a token has: set_status answers "drafts only" before it looks for the item.
    private async Task<string> ProbeAsync()
    {
        var (_, _, text) = await ToolAsync("/mcp/editor", "set_status", new JsonObject { ["path"] = "posts/mcp-test-probe.md", ["version"] = "x", ["status"] = "draft" }, _access, record: false);
        return text.Contains("drafts only", StringComparison.Ordinal) ? "drafts"
            : text.Contains("edit but not publish", StringComparison.Ordinal) ? "edit"
            : "publish";
    }

    // The consent page's titles (F-0070).
    private static string Describe(string consent) => consent switch
    {
        "publish" => "Drafts, edits and publishing",
        "edit" => "Drafts and edits",
        _ => "Drafts only",
    };

    private async Task<(int Status, JsonNode? Json)> RefreshAsync(string? refresh)
    {
        using var form = new FormUrlEncodedContent([new("grant_type", "refresh_token"), new("refresh_token", refresh ?? ""), new("client_id", ReadCache().ClientId ?? "")]);
        using var response = await _http.PostAsync(new Uri(Base + "/oauth/token"), form);
        return ((int)response.StatusCode, await ReadJsonAsync(response));
    }

    private async Task StepAsync(string group, string name, Func<Task<(bool Ok, string Detail, int? Status)>> step)
    {
        var watch = Stopwatch.StartNew();
        _lastCallMs = null;
        try
        {
            var (ok, detail, status) = await step();
            Add(group, name, ok, detail, _lastCallMs ?? watch.Elapsed.TotalMilliseconds, status);
        }
        catch (Exception ex)
        {
            Add(group, name, false, $"{ex.GetType().Name}: {ex.Message}", watch.Elapsed.TotalMilliseconds, null);
        }
    }

    private double? _lastCallMs;

    private void Add(string group, string name, bool ok, string detail, double ms, int? status)
    {
        _results.Add(new Result(group, name, ok, detail, Math.Round(ms, 1), status));
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {ms,7:0} ms  {group}: {name} ({detail})");
    }

    private async Task<(int Status, bool IsError, string Text)> ToolAsync(string path, string tool, JsonObject arguments, string? token, bool record = true)
    {
        var (status, message) = await RpcAsync(path, "tools/call", new JsonObject { ["name"] = tool, ["arguments"] = arguments }, token, record);
        var result = message?["result"];
        var text = string.Concat((result?["content"]?.AsArray() ?? []).Select(c => c?["text"]?.GetValue<string>()));
        var isError = result?["isError"]?.GetValue<bool>() == true || message?["error"] is not null;
        return (status, isError, text.Length > 0 ? text : message?["error"]?["message"]?.GetValue<string>() ?? "");
    }

    private async Task<(int Status, JsonNode? Message)> RpcAsync(string path, string method, JsonNode @params, string? token, bool record = true)
    {
        using var response = await PostRpcRawAsync(path, method, @params, token);
        var body = await response.Content.ReadAsStringAsync();
        if (record)
        {
            // The attempt that got through, without any wait for the rate limit.
            _lastCallMs = _lastAttemptMs;
        }

        // Streamable HTTP answers with JSON or a short event stream whose data line is the message.
        var json = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
            ? body.Split('\n').Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].Trim()).LastOrDefault()
            : body;
        return ((int)response.StatusCode, string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json));
    }

    private double _lastAttemptMs;

    // A 429 from the site's rate limit is waited out (Retry-After) and the call made again, up to
    // three times, so a run never stops halfway with a post left public (F-0068). So is a 503
    // with Retry-After: a replica that just started answers it on the editor endpoint and the
    // OAuth server until its Key Vault secrets are in, up to 30 s after /health is green (T-0192).
    private async Task<HttpResponseMessage> PostRpcRawAsync(string path, string method, JsonNode @params, string? token)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++_id, ["method"] = method, ["params"] = @params };
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Base + path))
            {
                Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
            if (token is not null)
            {
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            }

            var watch = Stopwatch.StartNew();
            var response = await _http.SendAsync(request);
            _lastAttemptMs = watch.Elapsed.TotalMilliseconds;
            var starting = response.StatusCode == HttpStatusCode.ServiceUnavailable && response.Headers.RetryAfter is not null;
            if ((response.StatusCode != HttpStatusCode.TooManyRequests && !starting) || attempt == 3)
            {
                return response;
            }

            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(30);
            response.Dispose();
            if (starting)
            {
                Console.WriteLine($"  {path} is starting (its secrets aren't in yet): waiting {wait.TotalSeconds:0} s");
            }
            else
            {
                _rateLimitWaits++;
                Console.WriteLine($"  rate limited on {path}: waiting {wait.TotalSeconds:0} s");
            }

            await Task.Delay(wait + TimeSpan.FromSeconds(1));
        }
    }

    private int _rateLimitWaits;

    private static JsonObject Initialize() => new()
    {
        ["protocolVersion"] = "2025-06-18",
        ["capabilities"] = new JsonObject(),
        ["clientInfo"] = new JsonObject { ["name"] = "weesite-mcp-test", ["version"] = "1" },
    };

    private async Task<(int Status, JsonNode? Json)> GetJsonAsync(string path)
    {
        var watch = Stopwatch.StartNew();
        using var response = await _http.GetAsync(new Uri(Base + path));
        var json = await ReadJsonAsync(response);
        _lastCallMs = watch.Elapsed.TotalMilliseconds;
        return ((int)response.StatusCode, json);
    }

    private static async Task<JsonNode?> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        try
        {
            return string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Post(string title, string slug, string extra = "", string body = "A test post from the MCP test skill. It's archived at the end of a run.") =>
        $"---\ntitle: {title}\nslug: {slug}\ndate: {DateTime.UtcNow:yyyy-MM-dd}\ntags:\n- notes\n{extra}---\n\n{body}\n";

    private static string? Value(string json, string name)
    {
        try
        {
            return JsonNode.Parse(json)?[name]?.GetValue<string>();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string First(string text) => text.Length > 120 ? text[..120] + "…" : text;

    // Sends the test image to an upload address from create_media_upload, as curl -T would.
    private async Task<(int Status, string Text)> UploadAsync(string? url, string? authorization)
    {
        if (url is null || authorization is null)
        {
            return (0, "no upload address");
        }

        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(url)) { Content = new ByteArrayContent(Convert.FromBase64String(TestImage)) };
        request.Headers.TryAddWithoutValidation("Authorization", authorization);
        using var response = await _http.SendAsync(request);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Cache ReadCache()
    {
        try
        {
            return File.Exists(_cachePath) ? JsonSerializer.Deserialize<Cache>(File.ReadAllText(_cachePath)) ?? new Cache(null, null) : new Cache(null, null);
        }
        catch (JsonException)
        {
            return new Cache(null, null);
        }
    }

    // The refresh token is a credential: the file is the user's only.
    private void SaveCache(Cache cache)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_cachePath)!);
        File.WriteAllText(_cachePath, JsonSerializer.Serialize(cache));
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(_cachePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static void TryOpen(string url)
    {
        foreach (var opener in new[] { "wslview", "xdg-open", "open" })
        {
            try
            {
                using var process = Process.Start(new ProcessStartInfo(opener, url) { UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true });
                return;
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void Write()
    {
        var report = new
        {
            site = Base,
            siteName = _siteName,
            consent = options.Consent,
            lifecycle = options.Lifecycle,
            at = DateTimeOffset.UtcNow,
            passed = _results.Count(r => r.Passed),
            failed = _results.Count(r => !r.Passed),
            rateLimitWaits = _rateLimitWaits,
            results = _results,
        };
        File.WriteAllText(options.Report, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        Console.WriteLine($"\n{report.passed} passed, {report.failed} failed, {report.rateLimitWaits} waits for the rate limit. Results: {options.Report}");
    }
}
