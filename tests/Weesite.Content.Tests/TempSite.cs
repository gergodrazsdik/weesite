using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Weesite.Content.Tests;

/// <summary>A site in a temporary directory, with the editor, the loader and the catalog the app uses.</summary>
internal sealed class TempSite : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("weesite-editor-").FullName;
    private readonly ServiceProvider _services;

    /// <param name="wrap">A store around the file store for the editor, such as <see cref="QuirkyStore"/>; null for the file store itself.</param>
    public TempSite(Func<Sources.IContentStore, Sources.IContentStore>? wrap = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddContentFromFiles(_root);
        if (wrap is not null)
        {
            var files = services.Last(d => d.ServiceType == typeof(Sources.IContentStore));
            services.Remove(files);
            services.AddSingleton(wrap((Sources.IContentStore)files.ImplementationInstance!));
        }

        _services = services.BuildServiceProvider();
        _services.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    public string Root => _root;

    public ContentEditor Editor => _services.GetRequiredService<ContentEditor>();

    public Markdown.MarkdownRenderer Renderer => _services.GetRequiredService<Markdown.MarkdownRenderer>();

    public Task LoadAsync() => _services.GetRequiredService<ContentLoader>().LoadAsync(CancellationToken.None);

    public ContentCatalog Catalog => _services.GetRequiredService<ContentCatalogProvider>().Current;

    public void Dispose()
    {
        _services.Dispose();
        Directory.Delete(_root, recursive: true);
    }
}
