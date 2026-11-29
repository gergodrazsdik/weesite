namespace Weesite.Web.Tests;

/// <summary>
/// One <see cref="OAuthSite"/> for the tests of a class that only read (T-0217): each registers
/// its own app and gets its own grant, but none writes content, settings or editors, or moves the
/// clock. Without rate limits, as <see cref="SharedSite"/>: the tests' requests come from one address.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1812", Justification = "Created by TUnit for the tests that take it.")]
internal sealed class SharedOAuthSite : IAsyncDisposable
{
    /// <summary>Gets the site.</summary>
    public OAuthSite Site { get; } = new(unlimited: true);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => Site.DisposeAsync();
}
