using Microsoft.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// A browser context a test makes and closes itself (an admin's with <c>X-Test-Role</c>, one
/// without JavaScript, another viewport), through <see cref="OwnContexts.NewOwnContextAsync"/>.
/// Closing it first takes the script coverage of its pages (F-0305): the counts go with the
/// page, so what a test did there after its last load would otherwise be lost before any hook.
/// Without a coverage run it's the context and nothing more.
/// </summary>
/// <param name="context">The context.</param>
internal sealed class OwnContext(IBrowserContext context) : IAsyncDisposable
{
    /// <summary>Gets the context itself, for what this wrapper doesn't offer.</summary>
    public IBrowserContext Context => context;

    /// <summary>Opens a page in the context.</summary>
    /// <returns>The page.</returns>
    public Task<IPage> NewPageAsync() => context.NewPageAsync();

    /// <summary>Takes the coverage of the context's pages, then closes it.</summary>
    /// <returns>A task that completes once the context is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        await ScriptCoverage.BeforeCloseAsync(context);
        await context.DisposeAsync();
    }
}

/// <summary>Makes the browser contexts tests close themselves.</summary>
internal static class OwnContexts
{
    /// <summary>Makes a context the test closes itself, with <c>await using</c>.</summary>
    /// <param name="browser">The browser.</param>
    /// <param name="options">The context's options.</param>
    /// <returns>The context.</returns>
    public static async Task<OwnContext> NewOwnContextAsync(this IBrowser browser, BrowserNewContextOptions? options = null) =>
        new(await browser.NewContextAsync(options));
}
