using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Weesite.Content;

namespace Weesite.Search;

/// <summary>
/// Holds the search index for the current content catalog and rebuilds it in the background when
/// the catalog changes (a reload builds a new catalog), serving the previous index meanwhile, so no
/// request waits for a build (F-0102). Blob stays the only source of truth: chunk vectors are kept
/// in the vector store, so a build embeds only new or changed chunks (T-0069) and stores them.
/// A build embeds at most <c>Search:EmbedLimit</c> chunks (200); when more are missing, as after a
/// model change, it asks for a re-index, and the re-index job embeds the rest.
/// </summary>
public sealed class SearchIndexProvider(
    ContentCatalogProvider content,
    IEmbedder embedder,
    ILogger<SearchIndexProvider>? logger = null,
    IVectorStore? store = null,
    IConfiguration? configuration = null,
    IReindexRequests? reindex = null) : IDisposable
{
    /// <summary>The most chunks a build embeds unless <c>Search:EmbedLimit</c> says otherwise.</summary>
    public const int DefaultEmbedLimit = 200;

    private readonly Lock _lock = new();
    private readonly ILogger _logger = logger ?? NullLogger<SearchIndexProvider>.Instance;
    private readonly int _embedLimit = configuration?.GetValue<int?>("Search:EmbedLimit") ?? DefaultEmbedLimit;
    private bool _reindexRequested;
    private ContentCatalog? _catalog;
    private SearchIndex? _index;

    // The catalog whose build last failed: not tried again until the catalog or the stored vectors
    // change, so a failing build doesn't run again on every request (F-0247).
    private ContentCatalog? _failed;

    // The index before the current one: a request may still be searching it, so it's disposed
    // only when the next one replaces it.
    private SearchIndex? _retired;

    // The background build: whether it runs, and whether stored vectors were read since the last
    // build began, so the next build uses them even when the catalog is the same (F-0111).
    private bool _building;
    private bool _vectorsChanged;

    // Whether the index is on keywords until the model has loaded, and a build waits for it.
    private bool _waitingForModel;

    // Set once an index no longer waits for the model: built with it, or without one for good.
    private readonly TaskCompletionSource _complete = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _build = Task.CompletedTask;
    private bool _disposed;

    // What the store holds, by item, and every known vector by passage hash.
    private readonly VectorCache _vectors = new();

    /// <summary>Gets a value indicating whether an index has been built (readiness, T-0054).</summary>
    public bool IsBuilt { get; private set; }

    /// <summary>
    /// Gets a task that finishes once an index is built with the embedding model, or once it's
    /// clear none will be (no model, or it failed to load, or a build failed): for callers that
    /// need search by meaning, such as tests. Readiness doesn't wait for it (ADR 0012).
    /// </summary>
    public Task WhenComplete => _complete.Task;

    /// <summary>Gets the embedding model's ID.</summary>
    public string ModelId => embedder.ModelId;

    /// <summary>
    /// Raised, outside the provider's lock, after a new index has replaced the previous one: what
    /// was rendered from the previous one (a post's related posts) is out of date (F-0245).
    /// </summary>
    public event EventHandler? Swapped;

    /// <summary>
    /// Gets the latest index. The first call waits for the first build; later ones never wait:
    /// when the catalog has changed since, they start a build in the background and get the
    /// previous index until it's done.
    /// </summary>
    public SearchIndex Current
    {
        get
        {
            Task first;
            lock (_lock)
            {
                if (_index is not null)
                {
                    if (!ReferenceEquals(_catalog, content.Current) && !ReferenceEquals(_failed, content.Current))
                    {
                        StartBuild();
                    }

                    return _index;
                }

                first = StartBuild();
            }

            first.GetAwaiter().GetResult();
            lock (_lock)
            {
                return _index ?? throw new ObjectDisposedException(nameof(SearchIndexProvider));
            }
        }
    }

    /// <summary>Gets the save of newly embedded vectors that the last build started (tests wait for it).</summary>
    internal Task Saving { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Builds the index for the current catalog and stored vectors, unless it's already built for
    /// them, and waits for it.
    /// </summary>
    /// <returns>The index.</returns>
    public async Task<SearchIndex> RefreshAsync()
    {
        Task build;
        lock (_lock)
        {
            build = StartBuild();
        }

        await build;
        lock (_lock)
        {
            return _index ?? throw new ObjectDisposedException(nameof(SearchIndexProvider));
        }
    }

    /// <summary>
    /// Reads the stored vectors, so the next build reuses them. Called at startup and after each
    /// content reload, which is how vectors the re-index job wrote reach every replica.
    /// </summary>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>A task.</returns>
    public async Task LoadVectorsAsync(CancellationToken cancellationToken)
    {
        // While the model loads, its ID isn't known yet: the build after the load reads them (ADR 0012).
        if (store is null || embedder is LoadingEmbedder { IsLoaded: false } || embedder.Dimensions == 0)
        {
            return;
        }

        IReadOnlyDictionary<string, IReadOnlyDictionary<string, float[]>> items;
        try
        {
            items = await store.LoadAsync(embedder.ModelId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // A storage timeout is a failure like any other, also at startup, where it would
            // otherwise stop the app from starting (F-0208, F-0230).
            // Without stored vectors the build embeds everything: slower, not broken.
            SearchLog.LoadFailed(_logger, ex);

            return;
        }

        lock (_lock)
        {
            _vectors.Load(items);
            _vectorsChanged = true;
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _retired?.Dispose();
            _index?.Dispose();
            (_retired, _index) = (null, null);
        }
    }

    // Under the lock: starts the build loop unless it runs; it builds until the index matches the
    // catalog and the vectors, so a change made while it runs gets its own build.
    private Task StartBuild()
    {
        if (!_building && !_disposed)
        {
            _building = true;
            _build = Task.Run(BuildAsync);
        }

        return _build;
    }

    private async Task BuildAsync()
    {
        await Task.Yield();
        while (true)
        {
            ContentCatalog catalog;
            Dictionary<string, float[]> known;
            lock (_lock)
            {
                catalog = content.Current;
                if (_disposed || (_index is not null && (ReferenceEquals(_catalog, catalog) || ReferenceEquals(_failed, catalog)) && !_vectorsChanged))
                {
                    _building = false;
                    return;
                }

                _vectorsChanged = false;
                known = _vectors.Known;
            }

            // While the model loads, the index is built on keywords, so the replica can report
            // ready without it; the build after the load adds the embeddings (ADR 0012).
            var loading = embedder as LoadingEmbedder;
            var keywordsOnly = loading is { IsLoaded: false };

            // Outside the lock: embedding new chunks can take minutes on a small replica, and
            // requests keep the previous index meanwhile.
            SearchIndex? index = null;
            try
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                index = keywordsOnly
                    ? SearchIndex.Build(catalog, new NoEmbedder())
                    : SearchIndex.Build(catalog, embedder, hash => known.GetValueOrDefault(hash), _embedLimit);
                var elapsed = (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (keywordsOnly)
                {
                    SearchLog.BuiltOnKeywords(_logger, index.ChunkCount, elapsed);
                }
                else
                {
                    SearchLog.Built(_logger, index.ChunkCount, embedder.ModelId, index.EmbeddedCount, elapsed);
                }

                lock (_lock)
                {
                    if (_disposed)
                    {
                        _building = false;
                        return;
                    }

                    _retired?.Dispose();
                    (_retired, _index, _catalog, _failed) = (_index, index, catalog, null);
                    index = null;
                    IsBuilt = true;
                    if (keywordsOnly)
                    {
                        // Nothing to save or ask for without the model; once it's in, a build with it.
                        WaitForModel(loading!);
                    }
                    else
                    {
                        _complete.TrySetResult();
                        Remember(_index.ItemVectors);
                        if (_index.MissingCount > 0)
                        {
                            AskForReindex(_index.MissingCount);
                        }
                        else
                        {
                            // Asked again the next time chunks are missing, as after a large import.
                            _reindexRequested = false;
                        }
                    }
                }

                Swapped?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // One chunk the model can't embed, or SQLite failing: the previous index stays, and
                // the app starts on keywords when there's none yet (F-0247).
                SearchLog.BuildFailed(_logger, ex);

                if (!Failed(catalog))
                {
                    throw;
                }
            }
            catch
            {
                lock (_lock)
                {
                    _building = false;
                }

                throw;
            }
            finally
            {
                index?.Dispose();
            }
        }
    }

    // Under the lock: once the model has loaded, reads the stored vectors and builds again, though
    // the catalog may be the same (ADR 0012). Once per wait, however many builds ran meanwhile.
    private void WaitForModel(LoadingEmbedder loading)
    {
        if (_waitingForModel)
        {
            return;
        }

        _waitingForModel = true;
        _ = loading.WhenLoaded.ContinueWith(_ => ModelLoadedAsync(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
    }

    private async Task ModelLoadedAsync()
    {
        // Failing to read them is logged there; the build then embeds what it can.
        await LoadVectorsAsync(CancellationToken.None);
        lock (_lock)
        {
            _waitingForModel = false;
            _vectorsChanged = true;
            StartBuild();
        }
    }

    // After a failed build: remembers the catalog, and gives a first index on keywords alone.
    // False when even that failed: the build loop then stops and rethrows.
    private bool Failed(ContentCatalog catalog)
    {
        bool first;
        lock (_lock)
        {
            _failed = catalog;
            first = _index is null && !_disposed;
        }

        if (!first)
        {
            return true;
        }

        SearchIndex? keywords = null;
        try
        {
            keywords = SearchIndex.Build(catalog, new NoEmbedder());
            lock (_lock)
            {
                if (!_disposed)
                {
                    (_index, _catalog) = (keywords, catalog);
                    keywords = null;
                    IsBuilt = true;
                    _complete.TrySetResult();
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SearchLog.BuildFailed(_logger, ex);

            lock (_lock)
            {
                _building = false;
            }

            return false;
        }
        finally
        {
            keywords?.Dispose();
        }
    }

    // Under the lock: keeps the new vectors for later builds and saves the items whose chunks
    // changed in the background.
    private void Remember(IReadOnlyDictionary<string, IReadOnlyDictionary<string, float[]>> items)
    {
        var changed = _vectors.Remember(items);
        if (changed.Count > 0 && store is not null)
        {
            Saving = SaveAsync(store, changed);
        }
    }

    /// <summary>Gets how many vectors the provider keeps for builds (tests).</summary>
    internal int KnownVectors
    {
        get
        {
            lock (_lock)
            {
                return _vectors.Count;
            }
        }
    }

    private async Task SaveAsync(IVectorStore target, List<KeyValuePair<string, IReadOnlyDictionary<string, float[]>>> items)
    {
        await Task.Yield();
        try
        {
            foreach (var (key, vectors) in items)
            {
                await target.SaveAsync(embedder.ModelId, key, vectors, CancellationToken.None);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Nothing cancels it, so a cancellation is a storage timeout (F-0230).
            // The vectors stay in memory; the next build that misses them embeds them again.
            SearchLog.SaveFailed(_logger, items.Count, ex);
        }
    }

    // Under the lock: once until a build has every vector again, so replicas don't queue a run
    // on every rebuild while the job works (the request itself skips one already waiting).
    private void AskForReindex(int missing)
    {
        SearchLog.Missing(_logger, missing, _embedLimit);

        if (reindex is null || _reindexRequested)
        {
            return;
        }

        _reindexRequested = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await reindex.RequestAsync("search index (chunks without vectors)", CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Nothing cancels it, so a cancellation is a timeout (F-0230).
                SearchLog.RequestFailed(_logger, ex);
            }
        });
    }
}
