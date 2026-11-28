namespace Weesite.Web;

/// <summary>
/// A clean-up that runs soon after a start and then once a day (T-0204): every replica runs it,
/// so each step is safe to repeat. A failed run is logged and waits for the next day; shutting
/// down stops it quietly.
/// </summary>
/// <param name="time">The clock its waits run on.</param>
/// <param name="logger">Where it says what it did.</param>
internal abstract partial class DailyCleanUp(TimeProvider time, ILogger logger) : BackgroundService
{
    /// <summary>
    /// The latest a first run comes after a start. Not at startup, which has more urgent things to
    /// do, but soon after: a replica woken on a site that scales to zero stays only about five
    /// minutes, so a later first run might never come (F-0253, F-0272).
    /// </summary>
    public static readonly TimeSpan LatestFirstRun = TimeSpan.FromMinutes(3);

    /// <summary>The time between runs.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    /// <summary>Gets when the first run comes after a start: between one and <see cref="LatestFirstRun"/> minutes, each clean-up its own, so they don't all run at once.</summary>
    public abstract TimeSpan FirstRun { get; }

    /// <summary>Gets the clock.</summary>
    protected TimeProvider Time { get; } = time;

    /// <summary>Gets the logger.</summary>
    protected ILogger Logger { get; } = logger;

    /// <summary>Gets what it cleans up, as its log lines begin, such as <c>Page views</c>.</summary>
    protected abstract string What { get; }

    /// <summary>Runs the clean-up once and logs what it did.</summary>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>When it's done.</returns>
    protected abstract Task RunOnceAsync(CancellationToken cancellationToken);

    /// <inheritdoc />
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstRun, Time, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogFailed(Logger, What, e);
                }

                await Task.Delay(Every, Time, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{What}: the clean-up failed; it runs again tomorrow")]
    private static partial void LogFailed(ILogger logger, string what, Exception exception);
}
