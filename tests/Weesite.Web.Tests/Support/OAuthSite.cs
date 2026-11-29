using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Tests;

/// <summary>A test site with the editor signed in, a clock to move, and metadata documents to serve.</summary>
internal sealed class OAuthSite : IAsyncDisposable
{
    /// <summary>Where the tests' app is sent back to.</summary>
    public const string Redirect = "http://127.0.0.1:5555/callback";

    /// <summary>The editor endpoint, as the resource an app asks for.</summary>
    public const string Resource = "http://localhost/mcp/editor";

    private readonly SiteFactory _site;
    private readonly WebApplicationFactory<Program> _factory;

    public OAuthSite(IReadOnlyDictionary<string, string>? documents = null, EditorRole role = EditorRole.Admin, string? contentPath = null, bool unlimited = false)
    {
        _site = new SiteFactory(contentPath, unlimited);
        _factory = _site.WithTestSignIn().WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<TimeProvider>(Clock);

            // The fake documents answer at once; the 5 s limit only fails when the thread
            // pool is busy starting the other test apps.
            services.AddSingleton(new ClientDocumentTimeout(TimeSpan.FromSeconds(60)));
            services.AddHttpClient(ClientRegistry.HttpClientName)
                .ConfigurePrimaryHttpMessageHandler(() => new Documents(documents ?? new Dictionary<string, string>()));
        }));
        Services.GetRequiredService<IEditorStore>()
            .SetAsync(new Editor("editor@example.com", role, "test", DateTimeOffset.UtcNow), CancellationToken.None)
            .GetAwaiter().GetResult();
    }

    public TestClock Clock { get; } = new();

    public IServiceProvider Services => _factory.Services;

    public OAuthTokens Tokens => Services.GetRequiredService<OAuthTokens>();

    public HttpClient Client(EditorRole? role = EditorRole.Admin)
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        if (role is { } r)
        {
            client.DefaultRequestHeaders.Add("X-Test-Role", r.ToString());
        }

        return client;
    }

    public async Task<string> RegisterAsync(string redirect, string name = "Test app")
    {
        using var client = Client(role: null);
        using var response = await client.PostAsJsonAsync(new Uri("/oauth/register", UriKind.Relative), new { client_name = name, redirect_uris = new[] { redirect } });
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("client_id").GetString()!;
    }

    public static async Task<Dictionary<string, Microsoft.Extensions.Primitives.StringValues>> ConsentAsync(HttpClient client, string clientId, string redirect, string challenge, string decision = "allow", bool publish = false, string? choice = null, bool ask = false)
    {
        var url = AuthorizeUrl(clientId, redirect, challenge);
        using var page = await client.GetAsync(url);
        var html = await page.Content.ReadAsStringAsync();
        var fields = QueryHelpers.ParseQuery(url.OriginalString[url.OriginalString.IndexOf('?', StringComparison.Ordinal)..])
            .Select(p => new KeyValuePair<string, string>(p.Key, p.Value.ToString()))
            .Append(new("__RequestVerificationToken", Forms.Token().Match(html).Groups[1].Value))
            .Append(new("decision", decision))
            .Append(new("access", choice ?? (publish ? "publish" : "drafts")));
        if (ask)
        {
            fields = fields.Append(new("ask_before_publishing", "true"));
        }

        using var form = new FormUrlEncodedContent(fields);
        using var response = await client.PostAsync(new Uri("/oauth/authorize/decision", UriKind.Relative), form);
        return response.StatusCode == HttpStatusCode.Redirect
            ? Reply(response)
            : throw new InvalidOperationException($"The decision answered {response.StatusCode}.");
    }

    public static async Task<JsonElement> GrantAsync(HttpClient client, string clientId, bool publish = false, string? choice = null, bool ask = false)
    {
        var verifier = Verifier();
        var code = (await ConsentAsync(client, clientId, Redirect, Challenge(verifier), publish: publish, choice: choice, ask: ask))["code"].ToString();
        return await TokenAsync(client, ("grant_type", "authorization_code"), ("code", code), ("client_id", clientId), ("redirect_uri", Redirect), ("code_verifier", verifier));
    }

    public static async Task<JsonElement> TokenAsync(HttpClient client, params (string Name, string Value)[] fields)
    {
        using var response = await PostTokenAsync(client, fields);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return response.StatusCode == HttpStatusCode.OK
            ? json
            : throw new InvalidOperationException($"The token endpoint answered {json}.");
    }

    public static async Task<string?> TokenErrorAsync(HttpClient client, params (string Name, string Value)[] fields)
    {
        using var response = await PostTokenAsync(client, fields);
        return response.StatusCode == HttpStatusCode.BadRequest
            ? (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()
            : null;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        await _site.DisposeAsync();
    }

    private static async Task<HttpResponseMessage> PostTokenAsync(HttpClient client, (string Name, string Value)[] fields)
    {
        using var form = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)));
        return await client.PostAsync(new Uri("/oauth/token", UriKind.Relative), form);
    }

    public static string Verifier() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Challenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static Uri AuthorizeUrl(string clientId, string redirect, string? challenge, string method = "S256", string? resource = Resource)
    {
        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = clientId,
            ["redirect_uri"] = redirect,
            ["state"] = "xyz",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = method,
            ["resource"] = resource,
        };
        return new Uri(QueryHelpers.AddQueryString("/oauth/authorize", query.Where(p => p.Value is not null)), UriKind.Relative);
    }

    public static Dictionary<string, Microsoft.Extensions.Primitives.StringValues> Reply(HttpResponseMessage response) =>
        QueryHelpers.ParseQuery(new Uri(response.Headers.Location!.OriginalString).Query);

    /// <summary>Serves metadata documents by URL, 404 otherwise.</summary>
    private sealed class Documents(IReadOnlyDictionary<string, string> documents) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(documents.TryGetValue(request.RequestUri!.ToString(), out var body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
