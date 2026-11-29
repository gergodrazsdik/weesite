using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Weesite.Content;

namespace Weesite.Search;

/// <summary>
/// Builds the index at startup, and again in the background after each content reload, so no
/// search waits for it (ADR 0005).
/// </summary>
internal sealed partial class SearchWarmup(SearchIndexProvider search, ContentCatalogProvider content, ILogger<SearchWarmup> logger) : IHostedService
{
    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await search.LoadVectorsAsync(cancellationToken);
            await search.RefreshAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !cancellationToken.IsCancellationRequested)
        {
            // Search failing mustn't stop the site from starting (F-0247); the first search
            // tries again.
            LogStartFailed(ex);
        }

        content.Changed += Rebuild;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        content.Changed -= Rebuild;
        return Task.CompletedTask;
    }

    // The vectors first, so the build after a reload uses what the re-index job stored; a build a
    // request started meanwhile is followed by one with them (F-0111).
    private void Rebuild(object? sender, EventArgs e) =>
        _ = Task.Run(async () =>
        {
            try
            {
                await search.LoadVectorsAsync(CancellationToken.None);
                await search.RefreshAsync();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nothing cancels it, so a cancellation is a timeout, logged like any failure (F-0230).
                LogRebuildFailed(ex);
            }
        });

    [LoggerMessage(Level = LogLevel.Error, Message = "Rebuilding the search index after a content reload failed")]
    private partial void LogRebuildFailed(Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Building the search index at startup failed; the site starts without it")]
    private partial void LogStartFailed(Exception exception);
}
