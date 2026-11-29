using Microsoft.Extensions.Logging;

namespace Weesite.Search;

/// <summary>Log messages of search.</summary>
internal static partial class SearchLog
{
    /// <summary>Logs that the embedding model is missing.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="directory">Where the model was expected.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "No embedding model in {Directory}; search uses keywords only (run `just model`)")]
    public static partial void NoModel(ILogger logger, string directory);

    /// <summary>Logs that <c>Search:EmbeddingModel</c> names no model Weesite knows.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="name">The configured name.</param>
    /// <param name="models">The names it could be.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Search:EmbeddingModel is {Name}, which isn't one of {Models}; search uses keywords only")]
    public static partial void UnknownModel(ILogger logger, string name, string models);

    /// <summary>Logs that the embedding model failed to load.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="directory">The model's directory.</param>
    /// <param name="exception">What went wrong.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "The embedding model in {Directory} failed to load; search uses keywords only")]
    public static partial void ModelFailed(ILogger logger, string directory, Exception exception);

    /// <summary>Logs that the embedding model loaded (F-0107).</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="name">The model.</param>
    /// <param name="milliseconds">How long it took.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Embedding model {Name} loaded in {Milliseconds} ms")]
    public static partial void ModelLoaded(ILogger logger, string name, long milliseconds);

    /// <summary>Logs a build on keywords alone, made while the embedding model loads (ADR 0012).</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="chunks">The number of chunks.</param>
    /// <param name="milliseconds">How long it took.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Search index built on keywords while the embedding model loads: {Chunks} chunks, {Milliseconds} ms")]
    public static partial void BuiltOnKeywords(ILogger logger, int chunks, long milliseconds);

    /// <summary>Logs a finished index build.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="chunks">The number of chunks.</param>
    /// <param name="model">The embedding model's ID.</param>
    /// <param name="embedded">How many chunks were embedded rather than found stored.</param>
    /// <param name="milliseconds">How long it took.</param>
    [LoggerMessage(Level = LogLevel.Information, Message = "Search index built: {Chunks} chunks, embeddings {Model} ({Embedded} embedded, the rest stored), {Milliseconds} ms")]
    public static partial void Built(ILogger logger, int chunks, string model, int embedded, long milliseconds);

    /// <summary>Logs that chunks were left without vectors.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="missing">How many.</param>
    /// <param name="limit">The embed limit.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Missing} chunks have no stored vector and exceed the embed limit ({Limit}): they're found by keywords only until the re-index job runs")]
    public static partial void Missing(ILogger logger, int missing, int limit);

    /// <summary>Logs that asking for a re-index failed.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">What went wrong.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Asking for a re-index failed; use Re-embed all in the admin")]
    public static partial void RequestFailed(ILogger logger, Exception exception);

    /// <summary>Logs that building the search index failed (F-0247).</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">What went wrong.</param>
    [LoggerMessage(Level = LogLevel.Error, Message = "Building the search index failed; the previous index stays (keywords only when there's none) until the content changes")]
    public static partial void BuildFailed(ILogger logger, Exception exception);

    /// <summary>Logs that reading the stored vectors failed.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="exception">What went wrong.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Reading the stored vectors failed; the search index embeds every chunk")]
    public static partial void LoadFailed(ILogger logger, Exception exception);

    /// <summary>Logs that storing new vectors failed.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="items">How many items were to be saved.</param>
    /// <param name="exception">What went wrong.</param>
    [LoggerMessage(Level = LogLevel.Warning, Message = "Storing the vectors of {Items} items failed; they're embedded again next time")]
    public static partial void SaveFailed(ILogger logger, int items, Exception exception);
}
