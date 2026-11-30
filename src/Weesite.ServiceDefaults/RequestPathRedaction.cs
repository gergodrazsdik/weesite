using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Weesite.ServiceDefaults;

/// <summary>
/// Keeps what follows some path prefixes out of the logs, such as a link's token that still works.
/// ASP.NET Core puts every request's path in a log scope (<c>RequestPath</c>), which reaches every
/// line written during the request, in Application Insights and the console alike.
/// </summary>
public sealed class RequestPathRedaction
{
    /// <summary>What stands in for the part of the path left out.</summary>
    public const string Placeholder = "{token}";

    private const string ScopeKey = "RequestPath";

    private readonly string[] _prefixes;

    /// <summary>Initializes a new instance of the <see cref="RequestPathRedaction"/> class.</summary>
    /// <param name="prefixes">The prefixes whose rest is left out, such as <c>/admin/preview/link</c>.</param>
    public RequestPathRedaction(IEnumerable<string> prefixes)
    {
        ArgumentNullException.ThrowIfNull(prefixes);
        _prefixes = [.. prefixes];
    }

    /// <summary>Gets a path as it may be logged: under a prefix, the prefix and <see cref="Placeholder"/>.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The path, or the prefix and the placeholder.</returns>
    public string Redact(PathString path)
    {
        foreach (var prefix in _prefixes)
        {
            if (path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase, out var rest) && rest.HasValue)
            {
                return prefix + "/" + Placeholder;
            }
        }

        return path.ToString();
    }

    /// <summary>
    /// Gets a scope's state as it may be logged: a <c>RequestPath</c> entry under a prefix redacted,
    /// anything else as it is.
    /// </summary>
    /// <param name="scope">The scope's state.</param>
    /// <returns>The state, or a copy with the path redacted.</returns>
    public object? RedactScope(object? scope)
    {
        if (scope is not IReadOnlyList<KeyValuePair<string, object?>> entries)
        {
            return scope;
        }

        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i] is { Key: ScopeKey, Value: string path } && Redact(new PathString(path)) is var redacted && !string.Equals(redacted, path, StringComparison.Ordinal))
            {
                var copy = entries.ToArray();
                copy[i] = new(ScopeKey, redacted);
                return new RedactedScope(copy, entries.ToString()?.Replace(path, redacted, StringComparison.Ordinal) ?? "");
            }
        }

        return scope;
    }

    // A scope's entries with the path redacted, and its text, as the console writes it.
    private sealed class RedactedScope(KeyValuePair<string, object?>[] entries, string text) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public int Count => entries.Length;

        public KeyValuePair<string, object?> this[int index] => entries[index];

        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)entries).GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        public override string ToString() => text;
    }
}

/// <summary>Registers <see cref="RequestPathRedaction"/> for every logger.</summary>
public static class RequestPathRedactionExtensions
{
    /// <summary>
    /// Redacts the request path in the log scope of every logger that reads scopes (OpenTelemetry,
    /// the console) for paths under the prefixes. The logger factory takes the scope provider from
    /// the services; this one wraps the provider it would make itself, so the scopes it adds (the
    /// trace and span IDs) stay.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="prefixes">The path prefixes whose rest is left out.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddRequestPathRedaction(this IServiceCollection services, params string[] prefixes)
    {
        var redaction = new RequestPathRedaction(prefixes);
        services.AddSingleton(redaction);
        return services.AddSingleton<IExternalScopeProvider>(s => new RedactingScopeProvider(DefaultScopes(s), redaction));
    }

    // The scope provider the logger factory makes when it isn't given one, with its options: the
    // type is internal, so a factory of its own hands it to a provider that only keeps it.
    private static IExternalScopeProvider DefaultScopes(IServiceProvider services)
    {
        using var keeper = new ScopeKeeper();
        using (new LoggerFactory([keeper], services.GetRequiredService<IOptionsMonitor<LoggerFilterOptions>>(), services.GetService<IOptions<LoggerFactoryOptions>>()))
        {
            return keeper.Scopes ?? new LoggerExternalScopeProvider();
        }
    }

    private sealed class ScopeKeeper : ILoggerProvider, ISupportExternalScope
    {
        public IExternalScopeProvider? Scopes { get; private set; }

        public ILogger CreateLogger(string categoryName) => Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

        public void SetScopeProvider(IExternalScopeProvider scopeProvider) => Scopes = scopeProvider;

        public void Dispose()
        {
        }
    }

    private sealed class RedactingScopeProvider(IExternalScopeProvider inner, RequestPathRedaction redaction) : IExternalScopeProvider
    {
        public IDisposable Push(object? state) => inner.Push(state);

        // A closure, not a static lambda with a (callback, redaction, state) tuple: the .NET 11.0.100
        // SDK's ReadyToRun compiler fails on that generic tuple in this assembly ("Read out of
        // bounds" in its generic cycle check), so the image wouldn't build.
        public void ForEachScope<TState>(Action<object?, TState> callback, TState state) =>
            inner.ForEachScope((scope, s) => callback(redaction.RedactScope(scope), s), state);
    }
}
