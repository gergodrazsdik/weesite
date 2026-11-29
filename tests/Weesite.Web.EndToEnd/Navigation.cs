using Microsoft.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>
/// Page loads that survive a network change on the test machine (F-0037): when another test
/// project starts a container, the runner gains a network interface and Chromium aborts loads in
/// flight with <c>net::ERR_NETWORK_CHANGED</c>, or restarts them itself, which Playwright reports
/// as the load being "interrupted by another navigation" (to <c>chrome-error://</c> or to the same
/// address). Only those are retried; any other error fails the test. No page here navigates by
/// script while it loads (redirects are the server's), so an interruption is always the network.
/// </summary>
internal static class Navigation
{
    private const int Attempts = 3;

    /// <summary>Loads a page, retrying after a network change.</summary>
    /// <param name="page">The page.</param>
    /// <param name="url">The address.</param>
    /// <param name="options">Load options.</param>
    /// <returns>The response.</returns>
    public static Task<IResponse?> OpenAsync(this IPage page, string url, PageGotoOptions? options = null) =>
        RetryAsync(page, () => page.GotoAsync(url, options));

    /// <summary>Reloads a page, retrying after a network change.</summary>
    /// <param name="page">The page.</param>
    /// <returns>The response.</returns>
    public static Task<IResponse?> ReopenAsync(this IPage page) => RetryAsync(page, () => page.ReloadAsync());

    // Every load also goes through the script coverage, which does nothing unless a coverage run
    // turns it on (ScriptCoverage, T-0218).
    private static async Task<IResponse?> RetryAsync(IPage page, Func<Task<IResponse?>> load)
    {
        await ScriptCoverage.BeforeLoadAsync(page);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var response = await load();
                await ScriptCoverage.AfterLoadAsync(page);
                return response;
            }
            catch (PlaywrightException e) when (attempt < Attempts && IsNetworkChange(e))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 * attempt));
            }
        }
    }

    private static bool IsNetworkChange(PlaywrightException e) =>
        e.Message.Contains("ERR_NETWORK_CHANGED", StringComparison.Ordinal)
        || e.Message.Contains("is interrupted by another navigation to", StringComparison.Ordinal);
}
