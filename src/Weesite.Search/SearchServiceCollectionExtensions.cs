using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Weesite.Search;

/// <summary>Registers search.</summary>
public static class SearchServiceCollectionExtensions
{
    /// <summary>
    /// Adds the search index; <see cref="AddSearchWarmup"/> builds it at startup.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="start">The model's load, when the app started it before building the host (ADR 0012); otherwise it starts when the embedder is first asked for.</param>
    /// <returns>The services.</returns>
    public static IServiceCollection AddSearch(this IServiceCollection services, EmbedderStart? start = null)
    {
        services.AddSingleton<IEmbedder>(provider =>
        {
            var begun = start ?? EmbedderStart.Begin(provider.GetRequiredService<IConfiguration>());
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("Weesite.Search");

            // Once the host has started (at once if it has): Application Insights loses what's
            // logged before then (F-0264).
            if (provider.GetService<IHostApplicationLifetime>() is { } lifetime)
            {
                lifetime.ApplicationStarted.Register(() => begun.Report(logger));
            }
            else
            {
                begun.Report(logger);
            }

            return begun.Embedder;
        });
        services.TryAddSingleton<IVectorStore, MemoryVectorStore>();
        services.AddSingleton<SearchIndexProvider>();
        services.AddSingleton<Reindexer>();
        services.AddSingleton<HybridSearch>();
        return services;
    }

    /// <summary>
    /// Adds the warm-up that builds the index at startup: the web app's, not the re-index job's,
    /// which builds what it needs itself (T-0212). Call after the content's loader is added: the
    /// index is built once the content has loaded (hosted services start in registration order).
    /// </summary>
    /// <param name="services">The services, after <see cref="AddSearch"/>.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddSearchWarmup(this IServiceCollection services) =>
        services.AddHostedService<SearchWarmup>();
}
