using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Search;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// The web app on a copy of the repo's seed/ directory (so editor tests can save without touching
/// the seed), no storage needed. A page that sends <c>X-Test-Role: Admin</c> or <c>Author</c> is
/// signed in as that editor (brief, Testing); without it, nobody is.
/// </summary>
/// <param name="settings">App settings this site sets on top, such as a lower limit; none by default.</param>
internal sealed class SiteFactory(IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<Program>
{
    private readonly SiteCopy _copy = SiteCopy.Whole();

    /// <summary>Gets this site's copy of the seed, for tests that change it before the server starts.</summary>
    public string ContentPath => _copy.Root;

    /// <summary>
    /// A proof of work the browser solves in a few milliseconds, for <c>Visitor:ProofMaxNumber</c>
    /// on the sites of the tests that send forms (F-0243). A hard one took the best part of the
    /// tests' 5 s on a busy CI runner, and the tests that sent comments in the same seconds failed
    /// together. VisitorProofTests keeps the default difficulty.
    /// </summary>
    public const string EasyProof = "10";

    /// <summary>Gets the repo's seed/ directory.</summary>
    public static string SeedPath { get; } = Weesite.Tests.RepoPaths.Seed;

    /// <summary>
    /// Starts the server and waits for its search index with the embedding model, as a deployed
    /// replica takes traffic only once it's ready: the first page to need the index would otherwise
    /// wait for it. A replica reports ready on a keyword index while the model loads (ADR 0012);
    /// the tests wait for the model too, so search by meaning and related posts are there.
    /// </summary>
    /// <returns>The address the server listens on.</returns>
    public async Task<Uri> StartAsync()
    {
        UseKestrel(0);
        StartServer();
        var search = Services.GetRequiredService<SearchIndexProvider>();
        await Task.Run(() => search.Current);
        await search.WhenComplete.WaitAsync(TimeSpan.FromMinutes(2));
        return ClientOptions.BaseAddress;
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // This machine's user secrets never reach the tests (Program.cs, F-0229).
        builder.UseSetting("Testing:IgnoreUserSecrets", "true");

        builder.UseSetting("Content:Path", _copy.Root);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        // Embed the whole sample site in the first build, as the re-index job would on a deployed
        // site: otherwise each content change embeds up to 200 of the chunks still missing inside a
        // request, which takes longer than a page load may on CI's runners.
        builder.UseSetting("Search:EmbedLimit", "100000");

        // Placeholder clients, so the sign-in page shows both providers' buttons (axe, screenshots).
        // No test starts a sign-in: tests sign in through TestAuthHandler.
        builder.UseSetting("Authentication:Microsoft:ClientId", "e2e-microsoft");
        builder.UseSetting("Authentication:Microsoft:ClientSecret", "e2e-secret");
        builder.UseSetting("Authentication:Google:ClientId", "e2e-google");
        builder.UseSetting("Authentication:Google:ClientSecret", "e2e-secret");
        builder.ConfigureTestServices(services => services.AddTestSignIn());
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _copy.Dispose();
        }
    }

}
