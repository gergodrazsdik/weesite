using Deque.AxeCore.Playwright;
using Microsoft.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>The analytics page in the browser: tabs, the table dialog, updates in place and the skeleton.</summary>
internal sealed partial class EditorTests
{
    [Test]
    public async Task Analytics_lists_are_tabs_the_table_opens_in_a_dialog_and_the_report_refreshes_in_place()
    {
        // T-0145.
        await Page.Clock.InstallAsync();
        await Page.OpenAsync(site.At("/admin/analytics"));
        var tabs = Page.GetByRole(AriaRole.Tablist, new() { Name = "Reports" });
        var bots = tabs.GetByRole(AriaRole.Tab, new() { Name = "Bots and AI agents" });

        // Tabs (pages, referring sites, bots and AI agents, countries, reactions): the arrow keys
        // move between them, and one panel shows.
        await Expect(tabs.GetByRole(AriaRole.Tab)).ToHaveCountAsync(5);
        await tabs.GetByRole(AriaRole.Tab, new() { Name = "Top pages" }).FocusAsync();
        await Page.Keyboard.PressAsync("ArrowRight");
        await Page.Keyboard.PressAsync("ArrowRight");
        await Expect(bots).ToBeFocusedAsync();
        await Expect(bots).ToHaveAttributeAsync("aria-selected", "true");
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).ToHaveCountAsync(1);
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).ToContainTextAsync("bot: Googlebot");

        // The per-day table in a dialog; Escape closes it and the focus goes back.
        var show = Page.GetByRole(AriaRole.Button, new() { Name = "Show as a table" });
        await show.ClickAsync();
        var dialog = Page.GetByRole(AriaRole.Dialog, new() { Name = "Page views by people, per day" });
        await Expect(dialog.GetByRole(AriaRole.Table)).ToBeVisibleAsync();

        // F-0182: every column fits (reactions made it six), with nothing to scroll sideways.
        await Assert.That(await dialog.Locator(".table-scroll").EvaluateAsync<bool>("r => r.scrollWidth <= r.clientWidth")).IsTrue();

        // F-0184: a close button beside the title, focused first; the one under the table stays.
        var closeButtons = dialog.GetByRole(AriaRole.Button, new() { Name = "Close" });
        await Expect(closeButtons).ToHaveCountAsync(2);
        await Expect(closeButtons.First).ToBeFocusedAsync();
        await Expect(closeButtons.First).ToBeInViewportAsync();
        await closeButtons.First.ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(show).ToBeFocusedAsync();
        await show.ClickAsync();
        await Expect(dialog.GetByRole(AriaRole.Table)).ToBeVisibleAsync();
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
        await Page.Keyboard.PressAsync("Escape");
        await Expect(show).ToBeFocusedAsync();

        // Thirty seconds later the report is fetched again: a new bot shows, in the same tab.
        await AddBotAsync("RefreshCheckBot");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Pause updates" })).ToBeVisibleAsync();
        await Page.SetViewportSizeAsync(1280, 500);
        await Page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");
        var scrolled = await Page.EvaluateAsync<double>("() => window.scrollY");
        await RefreshOnceAsync();
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).ToContainTextAsync("bot: RefreshCheckBot");
        await Expect(Page.GetByRole(AriaRole.Tab, new() { Name = "Bots and AI agents" })).ToHaveAttributeAsync("aria-selected", "true");
        await Assert.That(scrolled).IsGreaterThan(0);
        await Assert.That(await Page.EvaluateAsync<double>("() => window.scrollY")).IsEqualTo(scrolled);

        // Paused stays paused on another range, which loads the page again (F-0203), and asks for
        // no report until it's resumed; then the next one comes (F-0228).
        var requests = 0;
        await Page.RouteAsync("**/admin/analytics/report*", async route =>
        {
            Interlocked.Increment(ref requests);
            await route.ContinueAsync();
        });
        await Page.GetByRole(AriaRole.Button, new() { Name = "Pause updates" }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Last 7 days" }).ClickAsync();
        var resume = Page.GetByRole(AriaRole.Button, new() { Name = "Resume updates" });
        await Expect(resume).ToBeVisibleAsync();

        // The new page's own report first, or it's still on its way when the requests are counted (F-0243).
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).ToBeVisibleAsync(new() { Timeout = 30_000 });
        var loaded = Volatile.Read(ref requests);
        await AddBotAsync("PausedCheckBot");
        await Page.Clock.RunForAsync(61_000);
        await Assert.That(loaded).IsEqualTo(1);
        await Assert.That(Volatile.Read(ref requests)).IsEqualTo(loaded);
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).Not.ToContainTextAsync("PausedCheckBot");
        await resume.ClickAsync();
        await RefreshOnceAsync();
        await Expect(Page.GetByRole(AriaRole.Tabpanel)).ToContainTextAsync("bot: PausedCheckBot");
        await Assert.That(Volatile.Read(ref requests)).IsEqualTo(loaded + 1);
    }

    [Test]
    public async Task Analytics_updates_keep_the_focus_say_when_they_fail_and_catch_up_when_the_page_is_shown_again()
    {
        // F-0223. The report swapped in for itself: marked, so a test can tell when it was.
        await Page.Clock.InstallAsync();
        await Page.OpenAsync(site.At("/admin/analytics"));
        var swapped = Page.Locator("section.analytics[data-old]");
        async Task MarkAsync() => await Page.EvaluateAsync("() => { document.querySelector('section.analytics').dataset.old = '1'; }");

        // The focus on an element without an id (the country data's link) stays on it.
        await Page.GetByRole(AriaRole.Tab, new() { Name = "Countries" }).ClickAsync();
        var link = Page.GetByRole(AriaRole.Link, new() { Name = "DB-IP" });
        await link.FocusAsync();
        await MarkAsync();
        await RefreshOnceAsync();
        await Expect(swapped).ToHaveCountAsync(0);
        await Expect(link).ToBeFocusedAsync();

        // Updates that fail say so from the second in a row, the tries go on, and the next one that
        // comes clears it.
        var status = Page.Locator(".analytics-refresh [role=status]");
        await Page.RouteAsync("**/admin/analytics/report*", route => route.FulfillAsync(new() { Status = 302, Headers = new Dictionary<string, string> { ["Location"] = "/admin/sign-in" } }));
        await RefreshOnceAsync();
        await Expect(status).ToBeEmptyAsync();
        await RefreshOnceAsync();
        await Expect(status).ToHaveTextAsync("Updates aren't coming through. Still trying every 30 seconds; if you were signed out, reload the page.");
        await Page.UnrouteAsync("**/admin/analytics/report*");
        await MarkAsync();
        await RefreshOnceAsync();
        await Expect(swapped).ToHaveCountAsync(0);
        await Expect(status).ToBeEmptyAsync();
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();

        // Hidden, it doesn't update; shown again after missing one, it updates at once.
        await Page.EvaluateAsync("() => { Object.defineProperty(document, 'hidden', { configurable: true, get: () => true }); document.dispatchEvent(new Event('visibilitychange')); }");
        await MarkAsync();
        await Page.Clock.RunForAsync(31_000);
        await Expect(Page.Locator("section.analytics[data-old]")).ToHaveCountAsync(1);
        await Page.EvaluateAsync("() => { Object.defineProperty(document, 'hidden', { configurable: true, get: () => false }); document.dispatchEvent(new Event('visibilitychange')); }");
        await Expect(swapped).ToHaveCountAsync(0);
    }

    [Test]
    public async Task Analytics_shows_a_skeleton_until_the_report_comes_and_says_when_it_doesnt()
    {
        // F-0202: the page first, the report after. Held back here until the skeleton is checked.
        var release = new TaskCompletionSource();
        await Page.RouteAsync("**/admin/analytics/report*", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        await Page.OpenAsync(site.At("/admin/analytics?days=7"));
        var skeleton = Page.Locator("section.analytics.loading");

        await Expect(skeleton).ToHaveAttributeAsync("aria-busy", "true");
        await Expect(skeleton).ToHaveAccessibleNameAsync("Loading the report…");
        var axe = await Page.RunAxe();
        await Assert.That(axe.Violations.Select(v => $"{v.Id}: {v.Help}")).IsEmpty();
        release.SetResult();
        await Expect(skeleton).ToHaveCountAsync(0);
        await Expect(Page.Locator("section.analytics .stat-tiles dt").First).ToHaveTextAsync("Page views");
        await Expect(Page.Locator(".analytics-refresh")).ToBeVisibleAsync();

        // A report that doesn't come says so in place of the skeleton.
        await Page.UnrouteAsync("**/admin/analytics/report*");
        await Page.RouteAsync("**/admin/analytics/report*", route => route.FulfillAsync(new() { Status = 500, Body = "" }));
        await Page.ReloadAsync();
        await Expect(Page.GetByRole(AriaRole.Alert)).ToHaveTextAsync("The report didn't load. Reload the page to try again.");
        await Expect(Page.Locator("section.analytics[aria-busy]")).ToHaveCountAsync(0);
    }
}
