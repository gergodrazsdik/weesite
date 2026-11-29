using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Content;
using Weesite.Web.Admin;
using Weesite.Web.Email;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>Comments on posts (ADR 0011), by area in the CommentTests files; the helpers they share are here (T-0217).</summary>
internal sealed partial class CommentTests
{
    // The bulk form's post, with the values the page shows for the comments given (or values as given).
    private static async Task<HttpResponseMessage> BulkAsync(HttpClient admin, string page, string choice, params string[] ids) =>
        await PostBulkAsync(admin, page, choice, [.. Selections(page).Where(v => ids.Contains(v.Split('|')[0]))]);

    private static async Task<HttpResponseMessage> PostBulkAsync(HttpClient admin, string page, string choice, IEnumerable<string> values)
    {
        var token = Forms.Token().Match(page).Groups[1].Value;
        List<KeyValuePair<string, string>> fields = [new("do", choice), new("tab", "waiting"), new("__RequestVerificationToken", token)];
        fields.AddRange(values.Select(v => new KeyValuePair<string, string>("selected", v)));
        using var form = new FormUrlEncodedContent(fields);
        return await admin.PostAsync(new Uri("/admin/comments/bulk", UriKind.Relative), form);
    }

    // The values of the page's bulk checkboxes, read without a regex (the page is long).
    private static List<string> Selections(string page)
    {
        const string Marker = "form=\"bulk-moderation\" name=\"selected\" value=\"";
        List<string> values = [];
        for (var at = page.IndexOf(Marker, StringComparison.Ordinal); at >= 0; at = page.IndexOf(Marker, at, StringComparison.Ordinal))
        {
            at += Marker.Length;
            values.Add(page.Substring(at, page.AsSpan(at).IndexOf('"')));
        }

        return values;
    }

    private const string Moderators = "first@example.com, refused@example.com, third@example.com";

    private static DigestRun Digests(WebApplicationFactory<Program> site, IEmailSender mail, TimeProvider clock, IDigestStateStore? states = null) =>
        new(site.Services.GetServices<IDigest>(), states ?? new MemoryDigestStateStore(), mail, site.Services.GetRequiredService<ContentCatalogProvider>(), clock);

    /// <summary>A digest sender with the state it keeps, for a second replica to share.</summary>
    private sealed class DigestRun(IEnumerable<IDigest> digests, IDigestStateStore states, IEmailSender mail, ContentCatalogProvider content, TimeProvider clock) : IDisposable
    {
        private readonly DigestSender _sender = new(digests, states, mail, content, clock, NullLogger<DigestSender>.Instance);

        public IDigestStateStore States => states;

        public Task<int> RunOnceAsync(CancellationToken cancellationToken) => _sender.RunOnceAsync(cancellationToken);

        public void Dispose() => _sender.Dispose();
    }

    /// <summary>Sends, or fails for the recipients given a failure.</summary>
    private sealed class ScriptedSender : IEmailSender
    {
        private readonly Dictionary<string, Func<Exception?>> _failures = [with(StringComparer.OrdinalIgnoreCase)];

        public List<EmailMessage> Sent { get; } = [];

        public List<string> Tried { get; } = [];

        public bool IsConfigured => true;

        public Func<Exception?> this[string to]
        {
            set => _failures[to] = value;
        }

        /// <summary>Gets what a send waits for first, by recipient: a replica that stalls.</summary>
        public Dictionary<string, Task> Holds { get; } = [with(StringComparer.OrdinalIgnoreCase)];

        /// <summary>Gets what completes once a send waits for its hold.</summary>
        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Gets or sets what runs after each mail went.</summary>
        public Action? AfterSent { get; set; }

        public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Tried.Add(message.To);
            if (Holds.GetValueOrDefault(message.To) is { } hold)
            {
                Holding.TrySetResult();
                await hold;
            }

            if (_failures.GetValueOrDefault(message.To)?.Invoke() is { } failure)
            {
                throw failure;
            }

            Sent.Add(message);
            AfterSent?.Invoke();
        }
    }

    /// <summary>The memory store, counting how often the whole table is listed.</summary>
    private sealed class CountingCommentStore : ICommentStore
    {
        private readonly MemoryCommentStore _inner = new();
        private int _lists;

        public int Lists => Volatile.Read(ref _lists);

        public Task<Comment?> SaveAsync(Comment comment, CancellationToken cancellationToken) => _inner.SaveAsync(comment, cancellationToken);

        public Task<Comment?> GetAsync(string post, string id, CancellationToken cancellationToken) => _inner.GetAsync(post, id, cancellationToken);

        public Task<bool> DeleteAsync(string post, string id, CancellationToken cancellationToken, string? version = null) => _inner.DeleteAsync(post, id, cancellationToken, version);

        public Task<IReadOnlyList<Comment>> ListAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _lists);
            return _inner.ListAsync(cancellationToken);
        }

        public Task<string> VersionAsync(CancellationToken cancellationToken) => _inner.VersionAsync(cancellationToken);
    }

    private static TrackedRequest Request() => new();

    /// <summary>A request whose completion callbacks the test runs.</summary>
    private sealed class TrackedRequest
    {
        private readonly CompletingResponse _response = new();

        public TrackedRequest()
        {
            Context = new DefaultHttpContext();
            Context.Features.Set<IHttpResponseFeature>(_response);
        }

        public HttpContext Context { get; }

        public int Callbacks => _response.Callbacks.Count;

        public async Task CompleteAsync()
        {
            foreach (var (callback, state) in _response.Callbacks)
            {
                await callback(state);
            }
        }

        private sealed class CompletingResponse : HttpResponseFeature
        {
            public List<(Func<object, Task> Callback, object State)> Callbacks { get; } = [];

            public override void OnCompleted(Func<object, Task> callback, object state) => Callbacks.Add((callback, state));
        }
    }

    /// <summary>The counters, each count taking a minute of the test clock, as a throttled storage call might.</summary>
    private sealed class SlowLimits(IVisitorStore inner, TestClock clock) : IVisitorStore
    {
        public static readonly TimeSpan Delay = TimeSpan.FromMinutes(1);

        public Task<bool> TryCountAsync(string name, string hash, DateTimeOffset at, CountWindow window, int limit, CancellationToken cancellationToken)
        {
            clock.Advance(Delay);
            return inner.TryCountAsync(name, hash, at, window, limit, cancellationToken);
        }

        public Task<bool> TryUncountAsync(string name, string hash, DateTimeOffset at, CountWindow window, CancellationToken cancellationToken) =>
            inner.TryUncountAsync(name, hash, at, window, cancellationToken);

        public Task<bool> TryUseChallengeAsync(string challenge, DateTimeOffset expires, CancellationToken cancellationToken) =>
            inner.TryUseChallengeAsync(challenge, expires, cancellationToken);

        public Task<int> CleanUpAsync(DateOnly before, CancellationToken cancellationToken) => inner.CleanUpAsync(before, cancellationToken);
    }

    private static async Task<HttpResponseMessage> Decide(HttpClient editor, string post, string id, string decision, string? version = null) =>
        await editor.PostAsJsonAsync(new Uri("/visitor/comments/moderation", UriKind.Relative), new { post, id, decision, version });

    // Changes a comment once, just before the next save of one that was read, as another request
    // would between that read and that save.
    private sealed class RacingStore(MemoryCommentStore inner) : ICommentStore
    {
        private Func<Comment, Comment>? _meanwhile;

        public Func<Comment, Comment>? Meanwhile
        {
            get => Volatile.Read(ref _meanwhile);
            set => Volatile.Write(ref _meanwhile, value);
        }

        public async Task<Comment?> SaveAsync(Comment comment, CancellationToken cancellationToken)
        {
            if (comment.Version is not null && Interlocked.Exchange(ref _meanwhile, null) is { } change
                && await inner.GetAsync(comment.Post, comment.Id, cancellationToken) is { } current)
            {
                await inner.SaveAsync(change(current), cancellationToken);
            }

            return await inner.SaveAsync(comment, cancellationToken);
        }

        public Task<Comment?> GetAsync(string post, string id, CancellationToken cancellationToken) => inner.GetAsync(post, id, cancellationToken);

        public Task<bool> DeleteAsync(string post, string id, CancellationToken cancellationToken, string? version = null) => inner.DeleteAsync(post, id, cancellationToken, version);

        public Task<IReadOnlyList<Comment>> ListAsync(CancellationToken cancellationToken) => inner.ListAsync(cancellationToken);

        public Task<string> VersionAsync(CancellationToken cancellationToken) => inner.VersionAsync(cancellationToken);
    }

    // An output cache that counts its evictions.
    private sealed class CountingOutputCache : Microsoft.AspNetCore.OutputCaching.IOutputCacheStore
    {
        public int Evicted { get; private set; }

        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken)
        {
            Evicted++;
            return ValueTask.CompletedTask;
        }

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<byte[]?>(null);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }

    // A decision from a tab of the admin's Comments page, with the version that tab shows;
    // confirmed, as the dialog does for Delete (U-67), unless asked not to be.
    private static async Task<HttpResponseMessage> ModerateOn(HttpClient admin, string tab, string action, string id, bool confirmed = true)
    {
        var page = await admin.GetStringAsync(new Uri($"/admin/comments?tab={tab}", UriKind.Relative));
        var token = Forms.Token().Match(page).Groups[1].Value;
        using var form = new FormUrlEncodedContent([new("post", PostPath), new("id", id), new("version", VersionOn(page, id)), new("tab", tab), new(Confirmation.Field, confirmed ? "1" : ""), new("__RequestVerificationToken", token)]);
        return await admin.PostAsync(new Uri($"/admin/comments/{action}", UriKind.Relative), form);
    }

    private const string Post = "hello-world";

    private const string PostPath = "posts/hello-world.md";

    private const string Address = "203.0.113.41";

    // The site with the test sign-in, a quick proof of work, no minimum time unless asked, and the given changes.
    private static WebApplicationFactory<Program> Site(SiteFactory root, TimeProvider? clock = null, int? perHour = null, int minimumSeconds = 0, LogLines? log = null, Action<IWebHostBuilder>? more = null) =>
        root.WithTestSignIn().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Visitor:ProofMaxNumber", "10");
            builder.UseSetting("Visitor:MinimumSeconds", minimumSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (perHour is { } limit)
            {
                builder.UseSetting("Visitor:CommentsPerHour", limit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            if (log is not null)
            {
                builder.ConfigureLogging(l => l.AddProvider(log));
            }

            if (clock is not null)
            {
                builder.ConfigureServices(services => services.AddSingleton<TimeProvider>(clock));
            }

            more?.Invoke(builder);
        });

    private static CommentCatalog Catalog(ICommentStore store) => new(
        store,
        new NoOutputCache(),
        new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
        TimeProvider.System,
        NullLogger<CommentCatalog>.Instance);

    private static IReadOnlyList<Comment> Stored(WebApplicationFactory<Program> site) =>
        site.Services.GetRequiredService<ICommentStore>().ListAsync(CancellationToken.None).GetAwaiter().GetResult();

    private static async Task<(string Id, string Token)> SendAsync(HttpClient client, WebApplicationFactory<Program> site, string name, string text, string post = Post)
    {
        var answer = await Json(await Submit(client, site, name, text, post: post));
        return (answer.GetProperty("id").GetString()!, answer.GetProperty("token").GetString()!);
    }

    private static async Task<HttpResponseMessage> Submit(
        HttpClient client,
        WebApplicationFactory<Program> site,
        string name,
        string text,
        string post = Post,
        string? proof = null,
        string website = "",
        string? token = null,
        string address = Address)
    {
        token ??= (await Json(await client.GetAsync(new Uri($"/visitor/comments/form?post={post}", UriKind.Relative)))).GetProperty("token").GetString();
        proof ??= ProofOfWork.Solve(site.Services.GetRequiredService<ProofOfWork>().Create("comment"));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/visitor/comments", UriKind.Relative))
        {
            Content = JsonContent.Create(new { post, name, text, formToken = token, website, proof }),
        };
        request.Headers.Add("X-Forwarded-For", address);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> Own(HttpClient client, HttpMethod method, string id, string? token)
    {
        using var request = new HttpRequestMessage(method, new Uri($"/visitor/comments/{id}?post={Post}", UriKind.Relative));
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(CommentEndpoints.Scheme, token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> Edit(HttpClient client, WebApplicationFactory<Program> site, string id, string token, string text)
    {
        var proof = ProofOfWork.Solve(site.Services.GetRequiredService<ProofOfWork>().Create("comment"));
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri($"/visitor/comments/{id}?post={Post}", UriKind.Relative))
        {
            Content = JsonContent.Create(new { text, proof }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue(CommentEndpoints.Scheme, token);
        return await client.SendAsync(request);
    }

    // A decision from the admin's Comments page, with the version it shows for the comment (F-0209),
    // or the one given; confirmed, as the dialog does for Delete (U-67).
    private static async Task<HttpResponseMessage> Moderate(HttpClient admin, string action, string id, string post = PostPath, string? version = null)
    {
        var page = await admin.GetStringAsync(new Uri("/admin/comments", UriKind.Relative));
        var token = Forms.Token().Match(page).Groups[1].Value;
        using var form = new FormUrlEncodedContent([new("post", post), new("id", id), new("version", version ?? VersionOn(page, id)), new("tab", "waiting"), new(Confirmation.Field, "1"), new("__RequestVerificationToken", token)]);
        return await admin.PostAsync(new Uri($"/admin/comments/{action}", UriKind.Relative), form);
    }

    // The version the admin's Comments page shows for a comment; empty when it isn't there.
    private static string VersionOn(string page, string id)
    {
        var at = page.IndexOf($"id=\"comment-{id}\"", StringComparison.Ordinal);
        return at < 0 ? "" : System.Text.RegularExpressions.Regex.Match(page[at..], "name=\"version\" value=\"([^\"]*)\"").Groups[1].Value;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    {
        using (response)
        {
            return JsonElement.Parse(await response.Content.ReadAsStringAsync());
        }
    }

    private static void Close(SiteCopy copy, string post)
    {
        var path = Path.Combine(copy.Root, "content", post);
        var text = File.ReadAllText(path);
        var end = text.IndexOf("\n---\n", StringComparison.Ordinal);
        File.WriteAllText(path, text[..end] + "\ncomments: false" + text[end..]);
    }

    private static void Rewrite(SiteCopy copy, Action<JsonObject> change)
    {
        var path = Path.Combine(copy.Root, "settings", "site.json");
        var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        change(json);
        File.WriteAllText(path, json.ToJsonString());
    }

    // An output cache that keeps nothing, for catalogs outside an app.
    private sealed class NoOutputCache : Microsoft.AspNetCore.OutputCaching.IOutputCacheStore
    {
        public ValueTask EvictByTagAsync(string tag, CancellationToken cancellationToken) => ValueTask.CompletedTask;

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<byte[]?>(null);

        public ValueTask SetAsync(string key, byte[] value, string[]? tags, TimeSpan validFor, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
