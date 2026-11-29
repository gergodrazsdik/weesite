using System.Diagnostics;
using System.Globalization;

namespace Weesite.Web.Tests;

/// <summary>
/// Waits for a condition the app's background work makes true: checks it at once, then every
/// 20 ms, until it holds or the timeout passes, and then fails saying what it waited for. Wait on
/// a condition, never for a time (F-0228, T-0219). Code that waits on the app's clock moves a
/// <see cref="TestClock"/> instead.
/// </summary>
internal static class Eventually
{
    /// <summary>How long to wait when a test doesn't say: long enough for a busy runner.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(20);

    /// <summary>Waits until a condition holds.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="what">What it waits for, for the failure message ("the writer to store 3 views").</param>
    /// <param name="timeout">How long at most; <see cref="DefaultTimeout"/> when null.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    /// <exception cref="TimeoutException">The condition didn't hold in time.</exception>
    public static Task TrueAsync(Func<bool> condition, string what, TimeSpan? timeout = null) =>
        TrueAsync(() => Task.FromResult(condition()), what, timeout);

    /// <summary>Waits until a condition that has to be checked asynchronously (a request, say) holds.</summary>
    /// <param name="condition">The condition.</param>
    /// <param name="what">What it waits for, for the failure message.</param>
    /// <param name="timeout">How long at most; <see cref="DefaultTimeout"/> when null.</param>
    /// <returns>A task that completes when the condition holds.</returns>
    /// <exception cref="TimeoutException">The condition didn't hold in time.</exception>
    public static async Task TrueAsync(Func<Task<bool>> condition, string what, TimeSpan? timeout = null)
    {
        var limit = timeout ?? DefaultTimeout;
        var started = Stopwatch.GetTimestamp();
        while (!await condition())
        {
            if (Stopwatch.GetElapsedTime(started) >= limit)
            {
                throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"Waited {limit.TotalSeconds:0.#} s for {what}, and it didn't happen."));
            }

            await Task.Delay(Interval);
        }
    }
}
