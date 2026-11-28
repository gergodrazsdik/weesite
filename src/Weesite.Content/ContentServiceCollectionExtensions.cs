using Azure.Storage.Blobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Weesite.Content.Markdown;
using Weesite.Content.Sources;

namespace Weesite.Content;

/// <summary>Registers the content services.</summary>
public static class ContentServiceCollectionExtensions
{
    /// <summary>Reads content from a directory (tests, previews).</summary>
    /// <param name="services">The services.</param>
    /// <param name="root">The directory with <c>content/</c> and <c>settings/</c>.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddContentFromFiles(this IServiceCollection services, string root)
    {
        // One instance for reading and writing, so the version marker it bumps is the one it reads (T-0208).
        var store = new FileContentStore(root);
        services.AddSingleton<IContentSource>(store);
        services.AddSingleton<IContentStore>(store);
        services.AddSingleton<IMediaStore>(new FileMediaStore(Path.Combine(root, ContentContainers.Media)));
        return services.AddContentCore();
    }

    /// <summary>
    /// Reads content from Blob Storage. The <see cref="BlobServiceClient"/> must be registered
    /// already (the web app uses Aspire's client integration).
    /// </summary>
    /// <param name="services">The services.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddContentFromBlobs(this IServiceCollection services)
    {
        services.AddSingleton(sp => new BlobContentStore(
            sp.GetRequiredService<BlobServiceClient>(),
            sp.GetRequiredService<VersionRetention>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<ILogger<BlobContentStore>>()));
        services.AddSingleton<IContentSource>(sp => sp.GetRequiredService<BlobContentStore>());
        services.AddSingleton<IContentStore>(sp => sp.GetRequiredService<BlobContentStore>());
        services.AddSingleton<IMediaStore, BlobMediaStore>();
        services.AddSingleton<ContentSeeder>();
        return services.AddContentCore();
    }

    private static IServiceCollection AddContentCore(this IServiceCollection services)
    {
        services.AddSingleton<ContentCatalogProvider>();
        services.AddSingleton(provider =>
        {
            // Without the native library (a build without Rust), or with one that can't list its
            // languages (F-0271), code renders plain: say so once.
            var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger<CodeHighlighter>();
            var highlighter = new CodeHighlighter(logger: logger);
            if (!CodeHighlighter.IsAvailable)
            {
                HighlighterLog.Missing(logger);
            }
            else if (CodeHighlighter.LanguagesFailure is { } failure)
            {
                HighlighterLog.NoLanguages(logger, failure);
            }

            return highlighter;
        });
        services.AddSingleton<MarkdownRenderer>();
        // The loader runs once at startup (a hosted service), then the reloader keeps it current.
        services.AddSingleton<ContentLoader>();
        services.AddHostedService(sp => sp.GetRequiredService<ContentLoader>());
        services.AddSingleton<ContentReloader>();
        services.AddSingleton<ContentEditor>();
        services.AddSingleton<Media.MediaLibrary>();
        services.AddSingleton<AuthorProfiles>();
        services.AddSingleton<SiteSettingsEditor>();
        services.AddHostedService(sp => sp.GetRequiredService<ContentReloader>());
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => VersionRetention.From(sp.GetRequiredService<IConfiguration>()));
        return services;
    }
}

/// <summary>Log messages of the code highlighter.</summary>
internal static partial class HighlighterLog
{
    /// <summary>Logs that the native highlighter isn't next to the app.</summary>
    /// <param name="logger">The logger.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The code highlighter's library isn't next to the app (a build without Rust?): code renders plain")]
    public static partial void Missing(ILogger logger);

    /// <summary>Logs that the native highlighter loaded but couldn't list its languages.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="reason">What it said.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "The code highlighter's library couldn't list its languages ({Reason}): code renders plain")]
    public static partial void NoLanguages(ILogger logger, string reason);
}
