using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Weesite.Web.Tests;

/// <summary>The daily clean-ups' schedule (T-0204, F-0272): soon after a start, then once a day.</summary>
internal sealed class DailyCleanUpTests
{
    private static readonly TimeSpan Enough = TimeSpan.FromSeconds(10);

    [Test]
    public async Task Every_clean_up_runs_first_within_three_minutes_of_a_start_and_not_with_another()
    {
        // F-0272: a replica woken on a site that scales to zero stays about five minutes, and the
        // clean-ups that waited five to nine minutes might never run there.
        await using var site = new SiteFactory();
        var cleanUps = site.Services.GetServices<IHostedService>().OfType<DailyCleanUp>().ToList();
        var others = typeof(DailyCleanUp).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract && t.Name.EndsWith("CleanUp", StringComparison.Ordinal) && !t.IsSubclassOf(typeof(DailyCleanUp)))
            .Select(t => t.Name);

        await Assert.That(cleanUps.Select(c => c.GetType().Name)).IsEquivalentTo(["OAuthCleanUp", "PageViewCleanUp", "VisitorCleanUp", "ReactionCleanUp", "MessageCleanUp", "CommentCleanUp"]);
        await Assert.That(others).IsEmpty();
        await Assert.That(cleanUps.All(c => c.FirstRun >= TimeSpan.FromMinutes(1) && c.FirstRun <= DailyCleanUp.LatestFirstRun)).IsTrue();
        await Assert.That(cleanUps.Select(c => c.FirstRun).Distinct().Count()).IsEqualTo(cleanUps.Count);
    }

    [Test]
    public async Task A_clean_up_runs_after_its_first_wait_then_every_day_and_a_failure_waits_for_the_next()
    {
        var clock = new WaitingClock();
        var log = new Lines();
        using var cleanUp = new CountingCleanUp(clock, log) { FailFirst = true };
        await cleanUp.StartAsync(CancellationToken.None);

        // ExecuteAsync runs on a thread of its own: move the clock once it waits, not before.
        await clock.Waiting.WaitAsync(Enough);
        clock.Fake.Advance(cleanUp.FirstRun - TimeSpan.FromSeconds(1));
        await Assert.That(cleanUp.Runs).IsEqualTo(0);

        clock.Fake.Advance(TimeSpan.FromSeconds(1));
        await cleanUp.Ran(1).WaitAsync(Enough);
        await clock.Waiting.WaitAsync(Enough);
        await Assert.That(log.All).Contains("Test things: the clean-up failed; it runs again tomorrow");

        clock.Fake.Advance(DailyCleanUp.Every);
        await cleanUp.Ran(2).WaitAsync(Enough);

        await cleanUp.StopAsync(CancellationToken.None);
        await Assert.That(cleanUp.Runs).IsEqualTo(2);
        await Assert.That(log.All).Count().IsEqualTo(1);
    }

    // A fake clock that says when something starts waiting on it (a timer is made).
    private sealed class WaitingClock : TimeProvider
    {
        public FakeTimeProvider Fake { get; } = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));

        public SemaphoreSlim Waiting { get; } = new(0);

        public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

        public override long TimestampFrequency => Fake.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow();

        public override long GetTimestamp() => Fake.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = Fake.CreateTimer(callback, state, dueTime, period);
            Waiting.Release();
            return timer;
        }
    }

    private sealed class CountingCleanUp(TimeProvider time, ILogger logger) : DailyCleanUp(time, logger)
    {
        private readonly List<TaskCompletionSource> _runs = [.. Enumerable.Range(0, 3).Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))];

        public override TimeSpan FirstRun => TimeSpan.FromMinutes(1);

        public bool FailFirst { get; init; }

        public int Runs { get; private set; }

        protected override string What => "Test things";

        public Task Ran(int times) => _runs[times - 1].Task;

        protected override Task RunOnceAsync(CancellationToken cancellationToken)
        {
            Runs++;
            _runs[Runs - 1].TrySetResult();
            return FailFirst && Runs == 1 ? throw new InvalidOperationException("The store is away (test).") : Task.CompletedTask;
        }
    }

    private sealed class Lines : ILogger
    {
        private readonly List<string> _all = [];

        public IReadOnlyList<string> All
        {
            get
            {
                lock (_all)
                {
                    return [.. _all];
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            lock (_all)
            {
                _all.Add(formatter(state, exception));
            }
        }
    }
}
