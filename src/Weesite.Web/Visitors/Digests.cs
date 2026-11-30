using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Weesite.Content;
using Weesite.Web.Email;

namespace Weesite.Web.Visitors;

/// <summary>A mail a digest sends: to one of the site's own people, never to a visitor.</summary>
/// <param name="To">The recipient.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Text">The plain text body.</param>
/// <param name="Html">The HTML body.</param>
internal sealed record DigestMail(string To, string Subject, string Text, string Html);

/// <summary>
/// An hourly digest (ADR 0011): what arrived in a time range, as mails. <see cref="DigestSender"/>
/// asks each registered digest once an hour at most, and sends what it builds.
/// </summary>
internal interface IDigest
{
    /// <summary>Gets the digest's name, which keys its state: such as <c>messages</c>.</summary>
    string Name { get; }

    /// <summary>Builds the mails for what arrived in a time range; none when nothing did.</summary>
    /// <param name="after">The start, left out: where the last digest ended.</param>
    /// <param name="until">The end, included.</param>
    /// <param name="cancellationToken">Stops the build.</param>
    /// <returns>The mails.</returns>
    Task<IReadOnlyList<DigestMail>> BuildAsync(DateTimeOffset after, DateTimeOffset until, CancellationToken cancellationToken);
}

/// <summary>Where a digest got to.</summary>
/// <param name="Until">The end of the range the last digest covered.</param>
/// <param name="SentAt">When the last digest was sent.</param>
/// <param name="Version">The state's version, for the conditional write; null when there's none yet.</param>
internal sealed record DigestState(DateTimeOffset Until, DateTimeOffset SentAt, string? Version)
{
    /// <summary>Gets the recipients the last digest still owes a mail, after a failure that may
    /// pass while others' mails went (F-0231); empty when it owes none.</summary>
    public IReadOnlyList<string> Owed { get; init; } = [];

    /// <summary>Gets where the range the owed mails cover starts; it ends at <see cref="Until"/>.</summary>
    public DateTimeOffset OwedAfter { get; init; }

    /// <summary>
    /// Gets when the replica sending the owed mails last wrote the state, or null when none is
    /// sending them: so another replica takes them over only once that one is gone (F-0316).
    /// </summary>
    public DateTimeOffset? SendingAt { get; init; }
}

/// <summary>
/// Keeps each digest's state, written only at the version read, so of two replicas only one
/// claims a digest: the one whose write succeeds sends it.
/// </summary>
internal interface IDigestStateStore
{
    /// <summary>Reads a digest's state.</summary>
    /// <param name="name">The digest.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The state, or null when it has none yet.</returns>
    Task<DigestState?> GetAsync(string name, CancellationToken cancellationToken);

    /// <summary>Writes a digest's state, if it's still at the version read.</summary>
    /// <param name="name">The digest.</param>
    /// <param name="state">The new state; its version is the one read (null: none existed).</param>
    /// <param name="cancellationToken">Stops the write.</param>
    /// <returns>The new version, or null when someone wrote first.</returns>
    Task<string?> TrySetAsync(string name, DigestState state, CancellationToken cancellationToken);
}

/// <summary>Digest state in memory: content from files (tests).</summary>
internal sealed class MemoryDigestStateStore : IDigestStateStore
{
    private readonly Lock _lock = new();
    private readonly Dictionary<string, DigestState> _states = [with(StringComparer.Ordinal)];
    private int _version;

    /// <inheritdoc />
    public Task<DigestState?> GetAsync(string name, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult(_states.GetValueOrDefault(name));
        }
    }

    /// <inheritdoc />
    public Task<string?> TrySetAsync(string name, DigestState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_lock)
        {
            if (_states.GetValueOrDefault(name)?.Version != state.Version)
            {
                return Task.FromResult<string?>(null);
            }

            var version = (++_version).ToString(CultureInfo.InvariantCulture);
            _states[name] = state with { Version = version };
            return Task.FromResult<string?>(version);
        }
    }
}

/// <summary>
/// Digest state in the <c>visitorlimits</c> table, partition <c>state</c>: a name, not a date,
/// so the daily clean-up of counters passes it by. Written with the ETag.
/// </summary>
/// <param name="tables">The table service.</param>
internal sealed class TableDigestStateStore(TableServiceClient tables) : IDigestStateStore
{
    private const string Partition = "state";
    private readonly TableClient _table = tables.GetTableClient("visitorlimits");
    private readonly TableCreation _creation = new();

    /// <inheritdoc />
    public async Task<DigestState?> GetAsync(string name, CancellationToken cancellationToken)
    {
        await _creation.EnsureAsync(_table, cancellationToken);
        var entity = await _table.GetEntityIfExistsAsync<TableEntity>(Partition, Row(name), cancellationToken: cancellationToken);
        return entity.HasValue && entity.Value is { } found
            ? new DigestState(found.GetDateTimeOffset("Until") ?? DateTimeOffset.MinValue, found.GetDateTimeOffset("SentAt") ?? DateTimeOffset.MinValue, found.ETag.ToString())
            {
                Owed = found.GetString("Owed") is { Length: > 0 } owed ? owed.Split('\n') : [],
                OwedAfter = found.GetDateTimeOffset("OwedAfter") ?? DateTimeOffset.MinValue,
                SendingAt = found.GetDateTimeOffset("SendingAt"),
            }
            : null;
    }

    /// <inheritdoc />
    public async Task<string?> TrySetAsync(string name, DigestState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        await _creation.EnsureAsync(_table, cancellationToken);
        var entity = new TableEntity(Partition, Row(name)) { ["Until"] = state.Until.ToUniversalTime(), ["SentAt"] = state.SentAt.ToUniversalTime() };
        if (state.Owed.Count > 0)
        {
            // Addresses hold no line breaks.
            entity["Owed"] = string.Join('\n', state.Owed);
            entity["OwedAfter"] = state.OwedAfter.ToUniversalTime();
        }

        if (state.SendingAt is { } sending)
        {
            entity["SendingAt"] = sending.ToUniversalTime();
        }

        try
        {
            var response = state.Version is null
                ? await _table.AddEntityAsync(entity, cancellationToken)
                : await _table.UpdateEntityAsync(entity, new ETag(state.Version), TableUpdateMode.Replace, cancellationToken);
            return response.Headers.ETag?.ToString();
        }
        catch (RequestFailedException e) when (e.Status is 409 or 412)
        {
            return null;
        }
    }

    private static string Row(string name) => VisitorKeys.Safe("digest|" + name);
}

/// <summary>
/// Sends the hourly digests (ADR 0011). Every minute, each replica looks at each digest: when the
/// last one went out an hour ago or more and something arrived since, it claims the digest by
/// writing its state at the version read (only one replica's write succeeds), then sends. So the
/// first thing after a quiet hour goes out within a few minutes, and later ones wait for the hour.
/// Each recipient's mail goes on its own (F-0231): one the server refuses for good (an address it
/// doesn't accept, or one that can't be read) is logged and not sent again; when every send failed
/// in a way that may pass, the state goes back and the next minute tries again; when some went,
/// the state keeps them sent and the next minutes send only the ones still owed, until the next
/// digest is due. A replica stopped or lost halfway leaves the rest owed for another: at once when
/// it stopped and said so, after <see cref="TakeOver"/> when it was lost, as it may still be in the
/// middle of a send (F-0269, F-0316). Without SMTP, nothing is sent and the state stays, so what's
/// waiting goes once mail is set up. Test scales to zero: a waiting digest goes when the app next wakes.
/// </summary>
/// <param name="digests">The digests.</param>
/// <param name="states">Their state.</param>
/// <param name="sender">The mail sender.</param>
/// <param name="content">The site, for the sender's name.</param>
/// <param name="time">The clock.</param>
/// <param name="logger">The logger.</param>
internal sealed partial class DigestSender(
    IEnumerable<IDigest> digests,
    IDigestStateStore states,
    IEmailSender sender,
    ContentCatalogProvider content,
    TimeProvider time,
    ILogger<DigestSender> logger) : BackgroundService
{
    /// <summary>How often a digest goes at most.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>How often each replica looks.</summary>
    public static readonly TimeSpan Tick = TimeSpan.FromMinutes(1);

    /// <summary>
    /// How far behind now a digest ends: an item kept a while after its time was taken (a save the
    /// storage SDK retried) would otherwise fall before the range the next digest covers. Two
    /// minutes, which the hourly cadence absorbs (F-0250); ten seconds missed slow saves.
    /// </summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMinutes(2);

    /// <summary>How far back the first digest looks, when there's no state yet.</summary>
    public static readonly TimeSpan FirstLook = TimeSpan.FromDays(1);

    /// <summary>
    /// How long after a replica last wrote a digest's state, mid-send, another may take over the
    /// mails it still owes: one send at most (the SMTP timeout) and a tick. Sooner, the first could
    /// still be sending a mail the state owes, and that recipient would get it twice (F-0316).
    /// </summary>
    public static readonly TimeSpan TakeOver = SmtpEmailSender.Timeout + Tick;

    /// <summary>Looks at every digest once, and sends those that are due.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>How many mails this replica sent.</returns>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        try
        {
            await sender.WhenReadyAsync(cancellationToken);
        }
        catch (SecretsUnavailableException)
        {
            // Not in yet: the next tick looks again, and the secrets' own log line says why.
            return 0;
        }

        if (!sender.IsConfigured)
        {
            return 0;
        }

        var sent = 0;
        foreach (var digest in digests)
        {
            try
            {
                sent += await RunAsync(digest, cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                LogFailed(logger, digest.Name, e);
            }
        }

        return sent;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using var timer = new PeriodicTimer(Tick, time);
            do
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Throwing out of here would stop the host, public site included (F-0313).
                    LogTickFailed(logger, e);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    private async Task<int> RunAsync(IDigest digest, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var state = await states.GetAsync(digest.Name, cancellationToken);
        if (state is { Owed.Count: > 0 })
        {
            return await SendOwedAsync(digest, state, now, cancellationToken);
        }

        if (state is not null && now - state.SentAt < Interval)
        {
            return 0;
        }

        var after = state?.Until ?? now - FirstLook;
        var until = now - Settle;
        if (until <= after)
        {
            return 0;
        }

        var mails = await digest.BuildAsync(after, until, cancellationToken);
        if (mails.Count == 0)
        {
            return 0;
        }

        // Claimed, owing every recipient: another replica's write now fails, and it waits the hour.
        // Should this replica stop halfway, the next minute sends the rest; should it be lost, the
        // first minute after TakeOver does (F-0269, F-0316).
        var claim = new DigestState(until, now, state?.Version) { Owed = [.. mails.Select(m => m.To).Distinct(StringComparer.OrdinalIgnoreCase)], OwedAfter = after, SendingAt = now };
        if (await states.TrySetAsync(digest.Name, claim, cancellationToken) is not { } claimed)
        {
            return 0;
        }

        var (sent, refused, version) = await SendAllAsync(digest.Name, claim with { Version = claimed }, mails, cancellationToken);
        if (sent + refused == 0 && version is not null && !cancellationToken.IsCancellationRequested)
        {
            // Nothing went: back as it was, so the next minute tries them all again.
            var back = state is null ? new DigestState(after, DateTimeOffset.MinValue, version) : state with { Version = version };
            await states.TrySetAsync(digest.Name, back, CancellationToken.None);
            return 0;
        }

        // Those that went stay sent; the next minutes send the rest (F-0231).
        if (sent > 0)
        {
            LogSent(logger, digest.Name, sent);
        }

        return sent;
    }

    // Sends the mails a digest still owes, rebuilt for their range, to those recipients only. Not
    // while another replica is sending them: one that wrote the state less than TakeOver ago may be
    // in the middle of a send, which the state can't say yet (F-0316). Each try claims the state
    // first, so one replica sends them; they're tried until the next digest is due, and then given
    // up, as that digest won't repeat them. A recipient the rebuilt digest has no mail for any more
    // (their comments moderated meanwhile, or no longer a moderator) is owed nothing.
    private async Task<int> SendOwedAsync(IDigest digest, DigestState state, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (state.SendingAt is { } sending && now - sending < TakeOver)
        {
            return 0;
        }

        if (await states.TrySetAsync(digest.Name, state with { SendingAt = now }, cancellationToken) is not { } claimed)
        {
            return 0;
        }

        if (now - state.SentAt >= Interval)
        {
            LogGaveUp(logger, digest.Name, state.Owed.Count);
            await states.TrySetAsync(digest.Name, state with { Version = claimed, Owed = [], SendingAt = null }, CancellationToken.None);
            return 0;
        }

        var owed = state.Owed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mails = (await digest.BuildAsync(state.OwedAfter, state.Until, cancellationToken)).Where(m => owed.Contains(m.To)).ToList();
        var still = state.Owed.Where(to => mails.Any(m => string.Equals(m.To, to, StringComparison.OrdinalIgnoreCase))).ToList();
        var (sent, _, _) = await SendAllAsync(digest.Name, state with { Version = claimed, Owed = still, SendingAt = now }, mails, cancellationToken);
        if (sent > 0)
        {
            LogSent(logger, digest.Name, sent);
        }

        return sent;
    }

    // Sends each mail on its own, to the recipients the claimed state owes. Before each mail after
    // the first (the claim stands for that one) it writes the state again, owing only those not
    // done yet (sent, or refused for good), and once more at the end: so a replica stopped or lost
    // halfway leaves only the rest owed (F-0269), and a write that fails means another replica took
    // over the rest, so this one stops rather than send a mail twice. Each of those writes says when
    // (SendingAt), so no other replica takes over while this one may be sending; the last says none
    // is, so the next minute, on any replica, may try what's still owed. A recipient whose send failed
    // in a way that may pass stays owed. Cancelled (shutting down), it stops, and what's left stays
    // owed for the next minute, on any replica. Returns how many went, how many the server refused
    // for good, and the state's version now, null once another replica took over.
    private async Task<(int Sent, int Refused, string? Version)> SendAllAsync(string name, DigestState claimed, IReadOnlyList<DigestMail> mails, CancellationToken cancellationToken)
    {
        var sent = 0;
        var refused = 0;
        var owed = claimed.Owed.ToList();
        var version = claimed.Version;
        for (var i = 0; i < mails.Count && !cancellationToken.IsCancellationRequested; i++)
        {
            // Not stopped with the app: once a mail went, the state must say so.
            if (i > 0 && (version = await states.TrySetAsync(name, claimed with { Version = version, Owed = [.. owed], SendingAt = time.GetUtcNow() }, CancellationToken.None)) is null)
            {
                return (sent, refused, null);
            }

            var mail = mails[i];
            try
            {
                await sender.SendAsync(new EmailMessage(mail.To, mail.Subject, mail.Text, mail.Html, content.Current.Site.Name), cancellationToken);
                sent++;
            }
            catch (Exception e) when (EmailFailure.IsPermanent(e))
            {
                // Sending again won't change it: done for this recipient, and said in the log.
                LogRefused(logger, name, e);
                refused++;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Shutting down: this one and the rest stay owed.
                break;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                LogSendFailed(logger, name, e);
                continue;
            }

            owed.RemoveAll(to => string.Equals(to, mail.To, StringComparison.OrdinalIgnoreCase));
        }

        // Done here, whatever is still owed: the next minute needn't wait for TakeOver.
        version = await states.TrySetAsync(name, claimed with { Version = version, Owed = [.. owed], SendingAt = null }, CancellationToken.None);
        return (sent, refused, version);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Digest {Name}: sent {Count} mails")]
    private static partial void LogSent(ILogger logger, string name, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Digest {Name}: sending a mail failed; trying again in a minute")]
    private static partial void LogSendFailed(ILogger logger, string name, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Digest {Name}: the mail server refused a recipient for good; it isn't sent again. Check the moderators' and the recipient's addresses")]
    private static partial void LogRefused(ILogger logger, string name, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Digest {Name}: {Count} mails still failed when the next digest was due; they aren't sent")]
    private static partial void LogGaveUp(ILogger logger, string name, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Digest {Name}: building it failed; trying again in a minute")]
    private static partial void LogFailed(ILogger logger, string name, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "The digests' look failed; trying again in a minute")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
