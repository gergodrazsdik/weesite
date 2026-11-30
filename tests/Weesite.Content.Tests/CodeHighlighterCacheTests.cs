using Weesite.Content.Markdown;

namespace Weesite.Content.Tests;

/// <summary>The blocks the highlighter keeps (T-0177), by the language a fence picks (F-0327).</summary>
internal sealed class CodeHighlighterCacheTests
{
    [Test]
    public async Task Two_languages_with_the_same_name_dont_share_a_blocks_html()
    {
        // F-0327: the blocks were kept by the language's name, and bat's JavaScript (htc) and
        // Weesite's (js) were both "JavaScript": the same code under the other fence came back as
        // the first one had come out.
        var calls = 0;
        var highlighter = new CodeHighlighter
        {
            State = new CodeHighlighter.Shared(() => [new CodeLanguage("Twin", ["one"]), new CodeLanguage("Twin", ["two"])]),
            Native = (code, language, _, _) =>
            {
                calls++;
                return new NativeHighlight($"<span class=\"hl-{language}\">{code}</span>", TimeSpan.Zero, HighlightStop.None);
            },
        };

        var one = highlighter.Highlight("x", "one");
        var two = highlighter.Highlight("x", "two");
        var again = highlighter.Highlight("x", "TWO");

        await Assert.That(one).IsEqualTo("<span class=\"hl-one\">x</span>");
        await Assert.That(two).IsEqualTo("<span class=\"hl-two\">x</span>");
        await Assert.That(again).IsEqualTo(two);
        await Assert.That(calls).IsEqualTo(2);
    }

    [Test]
    public async Task Each_language_the_library_lists_has_a_name_of_its_own()
    {
        // F-0327: the editor's Code block dialog lists them by name.
        var names = NativeHighlighter.Languages().Select(l => l.Name).ToList();

        await Assert.That(names.Distinct(StringComparer.OrdinalIgnoreCase).Count()).IsEqualTo(names.Count);
        await Assert.That(names).Contains("JavaScript").And.Contains("HTML Component");
    }
}
