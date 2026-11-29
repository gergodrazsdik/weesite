using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Weesite.Search;

/// <summary>
/// The embedding model's load, begun as soon as the configuration is read: the app begins it at
/// the start of <c>Program</c>, while Key Vault waits for its first token (ADR 0012), and search
/// registers it. What it has to say is logged once a logger exists (<see cref="Report"/>).
/// </summary>
public sealed class EmbedderStart
{
    private readonly Action<ILogger> _report;
    private int _reported;

    private EmbedderStart(IEmbedder embedder, Action<ILogger> report) => (Embedder, _report) = (embedder, report);

    /// <summary>Gets the embedder: loading in the background, or none when there's no model.</summary>
    public IEmbedder Embedder { get; }

    /// <summary>
    /// Begins loading the model <c>Search:EmbeddingModel</c> names (ADR 0008: bge-small-en-v1.5
    /// unless set), from <c>Search:ModelPath</c> or the app's <c>Models</c> folder.
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The load, begun.</returns>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000", Justification = "The embedder goes to the service container through AddSearch's factory, and the container disposes it.")]
    public static EmbedderStart Begin(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var name = configuration["Search:EmbeddingModel"];
        if (EmbeddingModel.Find(name) is not { } model)
        {
            return new(new NoEmbedder(), logger => SearchLog.UnknownModel(logger, name!, string.Join(", ", EmbeddingModel.All.Select(m => m.Name))));
        }

        var configured = configuration["Search:ModelPath"];
        var directory = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "Models", model.Name)
            : configured;
        if (!OnnxEmbedder.IsAvailable(directory, model))
        {
            return new(new NoEmbedder(), logger => SearchLog.NoModel(logger, directory));
        }

        // Loaded in the background (F-0107). A model that won't load leaves search on keywords
        // rather than the site down; what happened is logged once there's a logger.
        TimeSpan elapsed = default;
        Exception? failure = null;
        var loading = new LoadingEmbedder(() =>
        {
            try
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var embedder = new OnnxEmbedder(directory, model);
                elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                return embedder;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Not only ONNX Runtime's own errors: a tokenizer file that fails to read
                // would otherwise make every member of the embedder throw (F-0247).
                failure = ex;
                return new NoEmbedder();
            }
        });

        return new(loading, logger => loading.WhenLoaded.ContinueWith(
            _ =>
            {
                if (failure is not null)
                {
                    SearchLog.ModelFailed(logger, directory, failure);
                }
                else
                {
                    SearchLog.ModelLoaded(logger, model.Name, (long)elapsed.TotalMilliseconds);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default));
    }

    /// <summary>Logs, once, what the load found, and how it went when it has finished.</summary>
    /// <param name="logger">The logger.</param>
    public void Report(ILogger logger)
    {
        if (Interlocked.Exchange(ref _reported, 1) == 0)
        {
            _report(logger);
        }
    }
}
