using System.Collections.Frozen;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Weesite.Content.Markdown;

/// <summary>
/// Highlights code on the server into <c>&lt;span class="hl-…"&gt;</c> elements that the theme
/// colours (ADR 0002), with the native highlighter: syntect and bat's Sublime syntaxes in a Rust
/// library (ADR 0012, <see cref="NativeHighlighter"/>). Languages without a syntax, and every
/// block when the library isn't there, come out as plain, escaped text.
/// </summary>
/// <param name="lineTimeLimit">
/// The time a block cut short may have taken itself and still be kept as it came out: it would
/// take that again at every load (T-0177). A second by default; tests set less.
/// </param>
/// <param name="logger">Where a block the library fails on is logged, once each; none by default.</param>
public sealed partial class CodeHighlighter(TimeSpan? lineTimeLimit = null, ILogger? logger = null)
{
    // None given, nothing logged (F-0298): no check at each use.
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    /// <summary>
    /// Lines longer than this stay plain, and so does the rest of their block: highlighting time
    /// grows with a line's length, and such lines are minified or generated code (T-0122).
    /// </summary>
    public const int MaxLineLength = 1_000;

    /// <summary>Blocks longer than this, in characters, stay plain (T-0122).</summary>
    public const int MaxBlockLength = 20_000;

    private static readonly TimeSpan DefaultLineTimeLimit = TimeSpan.FromSeconds(1);

    // The library's languages and the blocks highlighted, shared by every highlighter: its
    // syntaxes load once per process and never change while the app runs.
    private static readonly Lazy<Shared> Default = new(() => new Shared(() => NativeHighlighter.IsAvailable ? NativeHighlighter.Languages() : []));

    // Fence names that ask for plain code on purpose: no syntax, and nothing to warn about.
    private static readonly FrozenSet<string> PlainNames = FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "text", "plaintext", "plain", "txt");

    private readonly TimeSpan _lineTimeLimit = lineTimeLimit ?? DefaultLineTimeLimit;

    /// <summary>Gets a value indicating whether the native highlighter is there; without it, code renders plain.</summary>
    public static bool IsAvailable => NativeHighlighter.IsAvailable;

    /// <summary>
    /// Gets why the library, though it loaded, couldn't list its languages, or null. Every block
    /// then renders plain, as without the library (F-0271).
    /// </summary>
    public static string? LanguagesFailure => Default.Value.Failure;

    /// <summary>Gets or sets the call into the library: tests stand in a failing one.</summary>
    internal Func<string, string, TimeSpan, int, NativeHighlight?> Native { get; init; } = NativeHighlighter.Highlight;

    /// <summary>Gets or sets the languages and the blocks highlighted: the library's; tests stand in their own.</summary>
    internal Shared State { get; init; } = Default.Value;

    /// <summary>Gets the languages with a syntax, by name, each with the fence names that pick it.</summary>
    public IReadOnlyList<CodeLanguage> Languages => State.Languages;

    /// <summary>
    /// Loads the library and its syntaxes and highlights one line of shell in the background, so
    /// the first render doesn't wait for them: the app starts it while Key Vault waits for its
    /// token (ADR 0012). Each other language compiles its patterns at its first block.
    /// </summary>
    /// <returns>How long it took.</returns>
    public static Task<TimeSpan> WarmUpAsync() => Task.Run(() =>
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        _ = new CodeHighlighter().Highlight("echo \"$HOME\" | tr a-z A-Z", "bash");
        return System.Diagnostics.Stopwatch.GetElapsedTime(started);
    });

    /// <summary>Gets a value indicating whether a fence name asks for plain, unhighlighted code.</summary>
    /// <param name="language">The fence's language.</param>
    /// <returns>True for <c>text</c>, <c>plaintext</c>, <c>plain</c> and <c>txt</c>.</returns>
    public static bool IsPlain(string? language) => language is not null && PlainNames.Contains(language);

    /// <summary>Gets a value indicating whether a fence language has a syntax.</summary>
    /// <param name="language">The fence's language, such as <c>csharp</c> or <c>sh</c>.</param>
    /// <returns>Whether the code will be highlighted.</returns>
    public bool Supports(string? language) => language is not null && State.Fences.ContainsKey(language);

    /// <summary>Renders code as HTML: highlighted spans if the language is known, escaped text otherwise.</summary>
    /// <param name="code">The code.</param>
    /// <param name="language">The fence's language, or null.</param>
    /// <param name="budget">
    /// The highlighting time left for the whole document; what doesn't fit stays plain. Without
    /// one, each block gets <see cref="HighlightBudget.PerDocument"/>.
    /// </param>
    /// <returns>HTML for inside <c>&lt;code&gt;</c>.</returns>
    public string Highlight(string code, string? language, HighlightBudget? budget = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        budget ??= new HighlightBudget();
        var shared = State;

        if (language is null || !shared.Fences.TryGetValue(language, out var syntax)
            || code.Length > MaxBlockLength || budget.Remaining <= TimeSpan.Zero)
        {
            return WebUtility.HtmlEncode(code);
        }

        // The same block comes out the same: what was highlighted is kept (see below), by the
        // language the fence picks, not its name, which two syntaxes could share (F-0327).
        if (shared.Cache.Find(syntax, code) is { } cached)
        {
            return cached;
        }

        NativeHighlight? result;
        try
        {
            result = Native(code, language, budget.Remaining, MaxLineLength);
        }
        catch (InvalidOperationException ex)
        {
            // The library failed on this block (it caught a panic): plain, as for no syntax. Kept
            // like that, so the same block doesn't fail and log again at every render (F-0271).
            var plain = WebUtility.HtmlEncode(code);
            shared.Cache.Keep(syntax, code, plain);
            LogBlockFailed(_logger, shared.Languages[syntax].Name, code.Length, ex.Message);

            return plain;
        }

        if (result is null)
        {
            return WebUtility.HtmlEncode(code);
        }

        budget.Spend(result.Spent);

        // A block coloured to the end is kept, and so is one that stopped at a line too long or a
        // line its syntax fails on, or ran out of time after taking a line's limit itself (T-0177):
        // it would only take that time again at every load, and come out the same. One cut short
        // because the document's other blocks used the time isn't kept: it gets its own turn in
        // another render.
        if (result.Stop is not HighlightStop.OutOfTime || result.Spent >= _lineTimeLimit)
        {
            shared.Cache.Keep(syntax, code, result.Html);
        }

        return result.Html;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The code highlighter failed on a {Language} block of {Length} characters ({Reason}): it renders plain")]
    private static partial void LogBlockFailed(ILogger logger, string language, int length, string reason);

    // The languages, the fence names that pick them, and the blocks highlighted.
    internal sealed class Shared
    {
        public Shared(Func<IReadOnlyList<CodeLanguage>> languages)
        {
            // A library that loaded but can't list its languages highlights nothing: every block
            // renders plain. Thrown from here, the Lazy above would keep the exception and every
            // CodeHighlighter, so every render with it, would throw instead (F-0271).
            try
            {
                Languages = languages();
            }
            catch (InvalidOperationException ex)
            {
                Languages = [];
                Failure = ex.Message;
            }

            // Each language is one syntax of the library's: a fence name maps to its place in the list.
            var fences = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var index = 0; index < Languages.Count; index++)
            {
                foreach (var fence in Languages[index].FenceNames)
                {
                    fences.TryAdd(fence, index);
                }
            }

            Fences = fences.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Gets the languages by name, with their fence names.</summary>
        public IReadOnlyList<CodeLanguage> Languages { get; }

        /// <summary>Gets why the languages couldn't be listed, or null.</summary>
        public string? Failure { get; }

        /// <summary>Gets the fence names, mapped to their languages' places in <see cref="Languages"/>.</summary>
        public FrozenDictionary<string, int> Fences { get; }

        /// <summary>Gets the blocks highlighted before, by language (its place in <see cref="Languages"/>) and code.</summary>
        public HighlightCache Cache { get; } = new();
    }
}

/// <summary>A language the highlighter knows.</summary>
/// <param name="Name">Its name, such as <c>C#</c>.</param>
/// <param name="FenceNames">The names that pick it after a code fence, the one the editor inserts first, such as <c>csharp</c>, <c>cs</c>.</param>
public sealed record CodeLanguage(string Name, IReadOnlyList<string> FenceNames);

/// <summary>
/// The time a document's code may spend being highlighted, all blocks together (T-0122): code
/// that doesn't fit stays plain. The highlighter checks it between lines.
/// </summary>
/// <remarks>Initializes a new instance of the <see cref="HighlightBudget"/> class.</remarks>
/// <param name="total">The time; <see cref="PerDocument"/> by default.</param>
public sealed class HighlightBudget(TimeSpan? total = null)
{
    /// <summary>The time a document gets: ordinary code takes a few milliseconds a block.</summary>
    public static readonly TimeSpan PerDocument = TimeSpan.FromSeconds(2);

    /// <summary>Gets the time left.</summary>
    public TimeSpan Remaining { get; private set; } = total ?? PerDocument;

    /// <summary>Takes time off the budget.</summary>
    /// <param name="time">The time spent.</param>
    public void Spend(TimeSpan time) => Remaining -= time;
}

/// <summary>
/// Highlighted blocks, by language (its place in the list of languages) and code, up to <see cref="MaxCharacters"/> in all; when full it
/// starts again, which costs one more render of each block, not correctness.
/// </summary>
internal sealed class HighlightCache
{
    /// <summary>The most characters of code and HTML kept (about 16 MB).</summary>
    public const int MaxCharacters = 8_000_000;

    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int Language, string Code), string> _blocks = new();
    private long _characters;

    /// <summary>Finds a block highlighted before.</summary>
    /// <param name="language">The language's place in the list.</param>
    /// <param name="code">The code.</param>
    /// <returns>Its HTML, or null.</returns>
    public string? Find(int language, string code) => _blocks.GetValueOrDefault((language, code));

    /// <summary>Keeps a highlighted block.</summary>
    /// <param name="language">The language's place in the list.</param>
    /// <param name="code">The code.</param>
    /// <param name="html">Its HTML.</param>
    public void Keep(int language, string code, string html)
    {
        if (Interlocked.Add(ref _characters, code.Length + html.Length) > MaxCharacters)
        {
            _blocks.Clear();
            Interlocked.Exchange(ref _characters, code.Length + html.Length);
        }

        _blocks.TryAdd((language, code), html);
    }
}
