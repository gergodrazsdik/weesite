using Microsoft.Playwright;

namespace Weesite.Web.EndToEnd;

/// <summary>What every admin page shares: lists' filters, page explanations, forms that post once, the sidebar, the export.</summary>
internal sealed partial class EditorTests
{
    [Test]
    public async Task Clearing_a_list_filter_shows_the_whole_list_again()
    {
        // F-0167: the field's clear button emptied it, but the list stayed filtered until Enter.
        await Page.OpenAsync(site.At("/admin/posts?q=hello"));
        var filter = Page.GetByRole(AriaRole.Searchbox, new() { Name = "Filter Posts" });
        await filter.FillAsync("h");
        await filter.PressAsync("Backspace");

        // Emptied by typing, the page stays as it is; cleared, the whole list comes back.
        await Expect(filter).ToHaveValueAsync("");
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex(@"/admin/posts\?q=hello$"));
        await filter.FillAsync("hello");
        await filter.PressAsync("Escape");

        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex(@"/admin/posts\?q=$"));
        await Expect(Page.GetByRole(AriaRole.Searchbox, new() { Name = "Filter Posts" })).ToHaveValueAsync("");
    }

    [Test]
    public async Task The_export_footer_box_applies_as_it_is_ticked()
    {
        // U-46: it needed a separate Update button; now the export changes in place.
        await Page.OpenAsync(site.At("/admin/export?path=posts%2Fnotes-on-static-rendering.md"));
        var box = Page.GetByLabel("End with “Originally published at” and the address");
        var source = Page.Locator("#export-html");
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Update" })).ToBeHiddenAsync();
        await Expect(source).Not.ToHaveValueAsync(new System.Text.RegularExpressions.Regex("Originally published at"));

        await box.CheckAsync();
        await Expect(source).ToHaveValueAsync(new System.Text.RegularExpressions.Regex("Originally published at"));
        await Expect(Page.GetByRole(AriaRole.Link, new() { Name = "Download .html" })).ToHaveAttributeAsync("href", new System.Text.RegularExpressions.Regex("footer=1"));
        await Expect(Page).ToHaveURLAsync(new System.Text.RegularExpressions.Regex("footer=1"));
        await Expect(box).ToBeFocusedAsync();

        await box.UncheckAsync();
        await Expect(source).Not.ToHaveValueAsync(new System.Text.RegularExpressions.Regex("Originally published at"));
    }

    [Test]
    public async Task A_pages_explanation_opens_under_the_info_button_and_closes_again()
    {
        // T-0160: the intro is under an (i) beside the title, a disclosure.
        await Page.OpenAsync(site.At("/admin/analytics"));
        var about = Page.Locator(".page-intro summary");
        var text = Page.Locator(".page-intro-text");

        await Expect(about).ToHaveAccessibleNameAsync("About this page");
        await Expect(text).ToBeHiddenAsync();
        await about.ClickAsync();
        await Expect(text).ToBeVisibleAsync();
        await Expect(text).ToContainTextAsync("no cookies");

        await Page.Keyboard.PressAsync("Escape");
        await Expect(text).ToBeHiddenAsync();
        await Expect(about).ToBeFocusedAsync();

        await Page.Keyboard.PressAsync("Enter");
        await Expect(text).ToBeVisibleAsync();

        // F-0224: Escape with the focus elsewhere belongs to what has it, not the explanation.
        await Page.EvaluateAsync("() => document.activeElement.blur()");
        await Page.Keyboard.PressAsync("Escape");
        await Expect(text).ToBeVisibleAsync();

        await Page.GetByRole(AriaRole.Heading, new() { Level = 1 }).ClickAsync();
        await Expect(text).ToBeHiddenAsync();
    }

    [Test]
    public async Task A_form_posts_once_while_its_answer_is_on_the_way()
    {
        // Held back a second, so the second press comes while the first is on its way (F-0201).
        var posts = new List<string?>();
        await Page.RouteAsync("**/admin/theme", async route =>
        {
            if (route.Request.Method == "POST")
            {
                lock (posts)
                {
                    posts.Add(route.Request.PostData);
                }

                await Task.Delay(1000);
            }

            await route.ContinueAsync();
        });
        await Page.OpenAsync(site.At("/admin/theme"));
        var check = Page.GetByRole(AriaRole.Button, new() { Name = "Check contrast" });

        // Two presses in a row, as a double click sends them; the second finds the form on its way.
        var busy = await check.EvaluateAsync<string>("b => { b.click(); const state = `${b.getAttribute('aria-disabled')} ${b.form.getAttribute('aria-busy')}`; b.click(); b.form.requestSubmit(b); return state; }");
        await Assert.That(busy).IsEqualTo("true true");

        await Expect(Page.GetByText("Every pair has enough contrast.")).ToBeVisibleAsync();
        await Expect(check).Not.ToHaveAttributeAsync("aria-disabled", "true");
        await Assert.That(posts.Count).IsEqualTo(1);
        await Assert.That(posts[0]).Contains("Action=check");
    }

    [Test]
    public async Task The_sidebar_keeps_the_editors_box_in_view()
    {
        // T-0107: at the bottom of a long page, sign out is still there without scrolling back.
        await Page.SetViewportSizeAsync(1280, 600);
        await Page.OpenAsync(site.At("/admin/settings"));
        var signOut = Page.GetByRole(AriaRole.Button, new() { Name = "Sign out" });
        await Expect(signOut).ToBeInViewportAsync();

        await Page.EvaluateAsync("() => window.scrollTo(0, document.documentElement.scrollHeight)");

        await Expect(signOut).ToBeInViewportAsync();
        await Expect(Page.GetByRole(AriaRole.Button, new() { Name = "Dark" })).ToBeInViewportAsync();
    }
}
