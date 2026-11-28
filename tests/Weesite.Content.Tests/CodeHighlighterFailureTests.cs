using Microsoft.Extensions.Logging;
using Weesite.Content.Markdown;

namespace Weesite.Content.Tests;

/// <summary>What the highlighter does when the native library fails (F-0271): plain code, said once.</summary>
internal sealed class CodeHighlighterFailureTests
{
    [Test]
    public async Task A_library_that_cant_list_its_languages_highlights_nothing_and_says_why()
    {
        var shared = new CodeHighlighter.Shared(() => throw new InvalidOperationException("The code highlighter failed to list its languages (-2)."));

        await Assert.That(shared.Languages).IsEmpty();
        await Assert.That(shared.Fences).IsEmpty();
        await Assert.That(shared.Failure).IsEqualTo("The code highlighter failed to list its languages (-2).");
    }

    [Test]
    public async Task The_real_library_lists_its_languages()
    {
        await Assert.That(CodeHighlighter.LanguagesFailure).IsNull();
    }

    [Test]
    public async Task A_block_the_library_fails_on_renders_plain_and_is_logged_once()
    {
        var log = new ListLogger();
        var calls = 0;
        var highlighter = new CodeHighlighter(logger: log)
        {
            Native = (_, _, _, _) =>
            {
                calls++;
                throw new InvalidOperationException("The code highlighter failed (-3).");
            },
        };
        // Code no other test highlights: the blocks highlighted are kept for the whole process.
        var code = $"echo \"<{Guid.NewGuid():N}>\"";

        var first = highlighter.Highlight(code, "bash");
        var second = highlighter.Highlight(code, "bash");

        await Assert.That(first).IsEqualTo(System.Net.WebUtility.HtmlEncode(code));
        await Assert.That(second).IsEqualTo(first);
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(log.Lines).Count().IsEqualTo(1);
        await Assert.That(log.Lines[0]).Contains("failed on a").And.Contains("(The code highlighter failed (-3).)");
    }

    private sealed class ListLogger : ILogger
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            Lines.Add(formatter(state, exception));
        }
    }
}
