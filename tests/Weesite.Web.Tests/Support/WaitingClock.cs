using Microsoft.Extensions.Time.Testing;

namespace Weesite.Web.Tests;

/// <summary>
/// A fake clock that says when something starts waiting on it (a timer is made), for background
/// loops that wait on the app's clock: move <see cref="Fake"/> once <see cref="Waiting"/> is
/// released, not before, as the loop runs on a thread of its own.
/// </summary>
internal sealed class WaitingClock : TimeProvider
{
    /// <summary>Gets the clock the tests move.</summary>
    public FakeTimeProvider Fake { get; } = new(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero));

    /// <summary>Gets a semaphore released once for every timer made.</summary>
    public SemaphoreSlim Waiting { get; } = new(0);

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => Fake.LocalTimeZone;

    /// <inheritdoc />
    public override long TimestampFrequency => Fake.TimestampFrequency;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Fake.GetUtcNow();

    /// <inheritdoc />
    public override long GetTimestamp() => Fake.GetTimestamp();

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = Fake.CreateTimer(callback, state, dueTime, period);
        Waiting.Release();
        return timer;
    }
}
