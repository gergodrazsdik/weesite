using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Playwright;
using TUnit.Core.Executors;
using TUnit.Core.Interfaces;
using TUnit.Playwright;
using Weesite.Web.EndToEnd;

[assembly: TestExecutor<ScriptCoverage.Executor>]

namespace Weesite.Web.EndToEnd;

/// <summary>
/// Chromium's V8 coverage of the site's scripts, for `just coverage` (T-0218). Off unless
/// <c>WEESITE_JS_COVERAGE</c> names a directory: then every page <see cref="Navigation.OpenAsync"/>
/// loads records precise block coverage through the CDP <c>Profiler</c> domain (the .NET binding
/// has no <c>Page.Coverage</c>), and each test writes what its pages ran to a file of its own
/// there, in V8's own format (<c>{"result": [{url, functions}]}</c>, as <c>NODE_V8_COVERAGE</c>
/// writes it), for <c>scripts/coverage-summary.py</c>. Only scripts from the site under test are
/// kept, without <c>lib/</c>: no inline scripts, no Playwright's own, no vendored packages.
/// </summary>
/// <remarks>
/// V8 keeps the counts until they're taken, across navigations in the same renderer, but they go
/// with the page: so the counts are taken after each load, when a context the test closes itself
/// closes (<see cref="OwnContext"/>, F-0305), and, when the test's body ends, from the pages still
/// open, before TUnit.Playwright closes them. Workers (the visitor proof's) aren't counted: they're
/// targets of their own. A coverage run launches Chromium without RenderDocument, so a page loaded
/// again keeps its block ranges (<see cref="LaunchForCoverage"/>, F-0307).
/// </remarks>
internal static class ScriptCoverage
{
    /// <summary>The variable that turns coverage on: the directory to write to.</summary>
    public const string Variable = "WEESITE_JS_COVERAGE";

    private static readonly string? Directory = Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } value ? value : null;

    private static readonly ConditionalWeakTable<IPage, Recorder> Recorders = [];

    private static readonly ConditionalWeakTable<TestContext, List<Recorder>> ByTest = [];

    /// <summary>Gets a value indicating whether coverage is recorded in this run.</summary>
    public static bool Enabled => Directory is not null;

    /// <summary>
    /// In a coverage run, launches Chromium without RenderDocument (F-0307). With it, each document
    /// gets a frame of its own, and a page loaded again, such as on a reload, reported its functions
    /// with a count but without block ranges: every line of a function that ran counted as covered,
    /// its untaken branches too, and which loads did changed from run to run.
    /// </summary>
    /// <param name="context">The discovery context, whose Playwright settings the tests launch with.</param>
    [Before(HookType.TestDiscovery)]
    public static void LaunchForCoverage(BeforeTestDiscoveryContext context)
    {
        if (Enabled)
        {
            // Replaces TUnit.Playwright's defaults, which set nothing more: Headless stays unset,
            // so HEADED=1 still opens a visible browser.
            context.Settings.PlaywrightSettings.DefaultBrowserTypeLaunchOptions = new() { Args = ["--disable-features=RenderDocument"] };
        }
    }

    /// <summary>Starts recording on a page before its first load; nothing when coverage is off.</summary>
    /// <param name="page">The page.</param>
    /// <returns>A task that completes once recording runs.</returns>
    public static Task BeforeLoadAsync(IPage page) =>
        Enabled && !Recorders.TryGetValue(page, out _) ? StartAsync(page) : Task.CompletedTask;

    /// <summary>Takes what the page has run so far; nothing when coverage is off.</summary>
    /// <param name="page">The page.</param>
    /// <returns>A task that completes once the counts are taken.</returns>
    public static Task AfterLoadAsync(IPage page) =>
        Enabled && Recorders.TryGetValue(page, out var recorder) ? recorder.TakeAsync() : Task.CompletedTask;

    /// <summary>Takes what a context's pages have run, before it closes; nothing when coverage is off.</summary>
    /// <param name="context">The context.</param>
    /// <returns>A task that completes once the counts are taken.</returns>
    public static async Task BeforeCloseAsync(IBrowserContext context)
    {
        if (!Enabled)
        {
            return;
        }

        foreach (var page in context.Pages)
        {
            if (Recorders.TryGetValue(page, out var recorder))
            {
                await recorder.TakeAsync();
            }
        }
    }

    private static async Task StartAsync(IPage page)
    {
        var test = TestContext.Current;
        if (test is null)
        {
            return;
        }

        try
        {
            var session = await page.Context.NewCDPSessionAsync(page);
            await session.SendAsync("Profiler.enable");
            await session.SendAsync("Profiler.startPreciseCoverage", new() { ["callCount"] = false, ["detailed"] = true });
            var recorder = new Recorder(page, session);
            Recorders.AddOrUpdate(page, recorder);
            var list = ByTest.GetValue(test, _ => []);
            lock (list)
            {
                list.Add(recorder);
            }
        }
        catch (PlaywrightException)
        {
            // Coverage never fails a test: a page closed meanwhile has nothing to record.
        }
    }

    // Takes the counts from the test's pages still open and writes everything its pages ran.
    private static async Task FinishAsync(TestContext test)
    {
        if (!ByTest.TryGetValue(test, out var list))
        {
            return;
        }

        ByTest.Remove(test);
        Recorder[] recorders;
        lock (list)
        {
            recorders = [.. list];
        }

        foreach (var recorder in recorders)
        {
            await recorder.TakeAsync();
        }

        var scripts = recorders.SelectMany(r => r.Scripts).ToArray();
        if (scripts.Length == 0)
        {
            return;
        }

        System.IO.Directory.CreateDirectory(Directory!);
        var details = test.Metadata.TestDetails;
        var name = $"{details.ClassType.Name}.{details.TestName}.{Guid.NewGuid():N}.json";
        await using var file = File.Create(Path.Combine(Directory!, name));
        await using var writer = new Utf8JsonWriter(file);
        writer.WriteStartObject();
        writer.WriteStartArray("result");
        foreach (var script in scripts)
        {
            script.WriteTo(writer);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>Runs each test, then writes the coverage of the pages it opened.</summary>
    internal sealed class Executor : ITestExecutor
    {
        /// <inheritdoc />
        public async ValueTask ExecuteTest(TestContext context, Func<ValueTask> action)
        {
            if (!Enabled)
            {
                await action();
                return;
            }

            try
            {
                await action();
            }
            finally
            {
                await FinishAsync(context);
            }
        }
    }

    // One page's CDP session and what it ran, script by script, take after take.
    private sealed class Recorder(IPage page, ICDPSession session)
    {
        private readonly List<JsonElement> _scripts = [];

        public IEnumerable<JsonElement> Scripts
        {
            get
            {
                lock (_scripts)
                {
                    return [.. _scripts];
                }
            }
        }

        // V8 resets its counts at each take: a take lists the functions that ran since the last one.
        public async Task TakeAsync()
        {
            if (page.IsClosed)
            {
                return;
            }

            JsonElement? taken;
            try
            {
                taken = await session.SendAsync("Profiler.takePreciseCoverage");
            }
            catch (PlaywrightException)
            {
                return;
            }

            if (taken is not { } result || !result.TryGetProperty("result", out var scripts))
            {
                return;
            }

            var mine = scripts.EnumerateArray().Where(s => IsSiteScript(s.GetProperty("url").GetString())).Select(s => s.Clone());
            lock (_scripts)
            {
                _scripts.AddRange(mine);
            }
        }

        // The site's own scripts: served by the site under test, not from lib/ (the vendored
        // packages). Inline scripts have the page's address and Playwright's evaluations none.
        private bool IsSiteScript(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var address)
            && Uri.TryCreate(page.Url, UriKind.Absolute, out var at)
            && address.Authority == at.Authority
            && address.AbsolutePath.EndsWith(".js", StringComparison.Ordinal)
            && !address.AbsolutePath.StartsWith("/lib/", StringComparison.Ordinal);
    }
}
