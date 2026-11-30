using Weesite.Content;

namespace Weesite.Web.Admin;

/// <summary>
/// Publishes scheduled posts and pages when their time comes (T-0147). The site already shows a
/// scheduled item from its time on (each replica reloads when one comes due), but its stored status
/// stayed "scheduled". Every <c>Content:ReloadSeconds</c> (30 by default; 0 turns it off, as it does
/// the reloads), each replica saves the due items as published, as <c>set_status</c> does, at the
/// version it read. Two replicas can try at once: the version check lets one write and refuses the
/// other, so no other coordination is needed. A published item's changes scheduled for a time are
/// published then too (T-0235). The save that wins is audited as the schedule's, and
/// it tells the content's listeners, IndexNow among them, once.
/// </summary>
internal sealed partial class ScheduledPublishing(
    ContentCatalogProvider content,
    ContentEditor editor,
    IAuditLog audit,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<ScheduledPublishing> logger) : BackgroundService
{
    /// <summary>The actor of the audit entries.</summary>
    public const string Actor = "schedule";

    // Items the editor refused to publish (a check that fails now), by path, with the catalog's
    // item that was refused: said once, and not read again until the content reloads, which gives
    // the item a new instance (F-0226).
    private readonly Dictionary<string, ContentItem> _refused = [with(StringComparer.Ordinal)];

    /// <summary>Publishes every scheduled item whose time has come.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>How many this replica published.</returns>
    public async Task<int> PublishDueAsync(CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var catalog = content.Current;
        var due = catalog.AllItems
            .Where(i => i.Status == ContentStatus.Scheduled && i.PublishAt <= now)
            .DistinctBy(i => i.SourcePath, StringComparer.Ordinal)
            .Where(i => !(_refused.TryGetValue(i.SourcePath, out var refused) && ReferenceEquals(refused, i)))
            .ToList();
        var published = 0;
        foreach (var item in due)
        {
            var path = item.SourcePath;
            // As stored now: another replica or an editor may have changed it since the catalog loaded.
            if (await editor.OpenAsync(path, cancellationToken) is not { } opened
                || opened.Draft.Status != ContentStatus.Scheduled || opened.Draft.PublishAt > now)
            {
                continue;
            }

            switch (await editor.SaveAsync(path, opened.Draft with { Status = ContentStatus.Published, PublishAt = null }, opened.ETag, cancellationToken))
            {
                case ContentSaved { Unchanged: false } saved:
                    await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Actor, AuditActions.StatusPublished, saved.Path), CancellationToken.None);
                    LogPublished(logger, saved.Path);
                    published++;
                    break;
                case ContentInvalid invalid:
                    if (!_refused.ContainsKey(path))
                    {
                        LogRefused(logger, path, invalid.Message);
                    }

                    _refused[path] = item;
                    break;
                default:
                    // A conflict: saved meanwhile, by another replica or an editor.
                    break;
            }
        }

        return published + await PublishDueChangesAsync(catalog, now, cancellationToken);
    }

    // A published item's pending changes whose time has come (T-0235), at the version stored now;
    // the same version check lets one replica publish them. Refused when the item changed since they
    // were started: said once, as a refused item is, and left for an editor to compare.
    private async Task<int> PublishDueChangesAsync(ContentCatalog catalog, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var published = 0;
        foreach (var path in catalog.WithPendingChanges.Order(StringComparer.Ordinal).ToList())
        {
            if (catalog.PendingOf(path) is not { Status: ContentStatus.Scheduled, PublishAt: { } due } changes || due > now
                || (_refused.TryGetValue(ChangesKey(path), out var refused) && ReferenceEquals(refused, changes)))
            {
                continue;
            }

            if (await editor.OpenForEditingAsync(path, cancellationToken) is not { Pending: true, ChangesAt: { } at } opened || at > now)
            {
                continue;
            }

            switch (await editor.PublishChangesAsync(path, opened.ETag, null, cancellationToken))
            {
                case ContentSaved { Unchanged: true } or ContentSaved { ChangesDropped: true }:
                    // Public already (another replica's publish half done): nothing published here (F-0322).
                    break;
                case ContentSaved saved:
                    await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), Actor, AuditActions.ChangesPublished, saved.Path), CancellationToken.None);
                    LogChangesPublished(logger, saved.Path);
                    published++;
                    break;
                case ContentInvalid invalid:
                    Refuse(path, changes, invalid.Message);
                    break;
                case ContentConflict { PublicChanged: true }:
                    Refuse(path, changes, "the item changed since its changes were started; compare them in the editor");
                    break;
                default:
                    // Saved or published meanwhile, by another replica or an editor.
                    break;
            }
        }

        return published;
    }

    private void Refuse(string path, ContentItem changes, string reason)
    {
        if (!_refused.ContainsKey(ChangesKey(path)))
        {
            LogChangesRefused(logger, path, reason);
        }

        _refused[ChangesKey(path)] = changes;
    }

    // Refused changes are kept apart from refused items, under the pending copy's path.
    private static string ChangesKey(string path) => ContentPaths.PendingOf(path);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var seconds = configuration.GetValue("Content:ReloadSeconds", 30);
        if (seconds <= 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(seconds), time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await PublishDueAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled item published: {Path}")]
    private static partial void LogPublished(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled item {Path} is due but couldn't be published: {Reason}")]
    private static partial void LogRefused(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Scheduled changes published: {Path}")]
    private static partial void LogChangesPublished(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled changes to {Path} are due but couldn't be published: {Reason}")]
    private static partial void LogChangesRefused(ILogger logger, string path, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing the scheduled items failed; trying again at the next check")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
