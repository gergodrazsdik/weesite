using System.Text.Json;
using Azure.Storage.Queues;
using Microsoft.AspNetCore.Antiforgery;
using Weesite.Content;
using Weesite.Search;
using Weesite.ServiceDefaults;

namespace Weesite.Web.Admin;

/// <summary>Asks for a re-index with a message on the <c>reindex</c> queue, which starts the re-index job (T-0069).</summary>
internal sealed class QueueReindexRequests(QueueServiceClient queues, TimeProvider time) : IReindexRequests
{
    /// <summary>The queue the re-index job listens to.</summary>
    public const string QueueName = "reindex";

    /// <inheritdoc />
    public async Task<bool> RequestAsync(string requestedBy, CancellationToken cancellationToken)
    {
        var queue = queues.GetQueueClient(QueueName);
        await queue.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

        // A request still waiting re-embeds everything anyway; one being run is taken off the queue
        // until it's done, so a press after a run starts asks again (for what changed since).
        var waiting = await queue.PeekMessagesAsync(1, cancellationToken);
        if (waiting.Value.Length > 0)
        {
            return false;
        }

        await SendAsync(requestedBy, cancellationToken);
        return true;
    }

    /// <summary>
    /// Sends a request without looking at the queue first: for the seed workflow, whose identity
    /// may only add messages (infra/app seed.tf; the queue is infra's). A second request waiting
    /// costs a run that finds nothing new.
    /// </summary>
    /// <param name="requestedBy">Who asks.</param>
    /// <param name="cancellationToken">Stops the request.</param>
    /// <returns>A task.</returns>
    public async Task SendAsync(string requestedBy, CancellationToken cancellationToken) =>
        await queues.GetQueueClient(QueueName).SendMessageAsync(JsonSerializer.Serialize(new { requestedBy, requestedAt = time.GetUtcNow() }), cancellationToken);
}

/// <summary>
/// Re-indexes inside the web app, in the background, one run at a time: content from files
/// (tests) and anywhere without a queue.
/// </summary>
internal sealed partial class InProcessReindexRequests(Reindexer reindexer, ContentCatalogProvider content, ILogger<InProcessReindexRequests> logger) : IReindexRequests, IDisposable
{
    private readonly SemaphoreSlim _running = new(1, 1);

    /// <summary>Gets the last run (tests wait for it).</summary>
    public Task Last { get; private set; } = Task.CompletedTask;

    private int _waiting;

    /// <inheritdoc />
    public Task<bool> RequestAsync(string requestedBy, CancellationToken cancellationToken)
    {
        // One run waiting at most: a second press before it starts adds nothing (F-0091 L30).
        if (Interlocked.CompareExchange(ref _waiting, 1, 0) != 0)
        {
            return Task.FromResult(false);
        }

        Last = Task.Run(async () =>
        {
            await _running.WaitAsync();
            Interlocked.Exchange(ref _waiting, 0);
            try
            {
                await reindexer.RunAsync(content.Current, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A background run has no caller to tell; the admin can try again.
                LogFailed(ex);
            }
            finally
            {
                _running.Release();
            }
        }, CancellationToken.None);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public void Dispose() => _running.Dispose();

    [LoggerMessage(Level = LogLevel.Error, Message = "Re-indexing in the web app failed")]
    private partial void LogFailed(Exception exception);
}

/// <summary>The admin's "Re-embed all" (brief, editor features).</summary>
internal static class ReindexEndpoint
{
    /// <summary>Maps <c>POST /admin/search/reindex</c>: admins only, with an antiforgery token.</summary>
    /// <param name="app">The app.</param>
    public static void MapReindex(this IEndpointRouteBuilder app)
    {
        app.MapPost("/search/reindex", async (HttpContext context, IAntiforgery antiforgery, IReindexRequests reindex, IAuditLog audit, TimeProvider time) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context))
            {
                return Results.BadRequest();
            }

            var cancel = context.RequestAborted;
            var actor = EditorClaims.Email(context.User);
            if (!await reindex.RequestAsync(actor, cancel))
            {
                return Results.Redirect("/admin/settings?reindex=waiting#search-index-heading");
            }

            // Requested: the audit entry isn't stopped with the request (F-0248).
            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), actor, AuditActions.ReindexRequested, "all posts and pages"), CancellationToken.None);
            return Results.Redirect("/admin/settings?reindex=1#search-index-heading");
        })
        .RequireAuthorization(EditorClaims.AdminPolicy)
        .DisableAntiforgery();
    }
}

/// <summary>
/// The re-index job (brief, Bulk re-indexing): the web app's image started with <c>reindex</c>.
/// Takes the waiting requests off the queue, loads the content from Blob, embeds every chunk,
/// stores the vectors and bumps the version marker, then deletes the requests. A run that fails
/// leaves them, so they come back and the job runs again; one that has failed
/// <see cref="MaxAttempts"/> times is dropped.
/// </summary>
internal static partial class ReindexJob
{
    /// <summary>How often a request is tried before it's dropped.</summary>
    public const int MaxAttempts = 3;

    /// <summary>
    /// How long a run may take: the job's replica timeout in infra/app (reindex.tf,
    /// <c>replica_timeout_in_seconds</c>), and so how long its requests stay hidden. A run the
    /// platform stops at the timeout leaves them visible again for its retry (F-0251); a longer
    /// lock had the retry find nothing while a later run did the whole work again.
    /// </summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Adds the job's services: the content and search, without the web app's hosted services
    /// (T-0212). The host starts for the telemetry alone, without which nothing would reach
    /// Application Insights (F-0264).
    /// </summary>
    /// <param name="builder">The job's host builder.</param>
    public static void Configure(HostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddServiceDefaults();
        builder.AddAzureBlobServiceClient("blobs");
        builder.AddAzureQueueServiceClient("queues");
        builder.Services.AddContentFromBlobs();
        builder.Services.AddSingleton<IVectorStore, BlobVectorStore>();
        builder.Services.AddSearch();
    }

    /// <summary>Runs the job.</summary>
    /// <param name="args">The command line after <c>reindex</c>.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        Configure(builder);
        using var host = builder.Build();
        var services = host.Services;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Weesite.ReindexJob");
        var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        var cancel = lifetime.ApplicationStopping;
        await using var started = await host.StartForTelemetryAsync(cancel);

        var queue = services.GetRequiredService<QueueServiceClient>().GetQueueClient(QueueReindexRequests.QueueName);
        await queue.CreateIfNotExistsAsync(cancellationToken: cancel);

        // Every waiting request at once: one run covers them all. They stay hidden while it runs.
        var messages = (await queue.ReceiveMessagesAsync(maxMessages: 32, visibilityTimeout: RunTimeout, cancellationToken: cancel)).Value;
        foreach (var dropped in messages.Where(m => m.DequeueCount > MaxAttempts))
        {
            LogDropped(logger, dropped.MessageId, dropped.DequeueCount);
            await queue.DeleteMessageAsync(dropped.MessageId, dropped.PopReceipt, cancel);
        }

        var pending = messages.Where(m => m.DequeueCount <= MaxAttempts).ToList();
        if (pending.Count == 0)
        {
            // Started without a request it can take (the scaler's count is approximate, or a
            // retry while another run holds them): a full re-embed would be paid for nothing.
            LogNothingToDo(logger);
            return 0;
        }

        var attempt = pending.Max(m => m.DequeueCount);
        LogStarting(logger, pending.Count, attempt);

        await services.GetRequiredService<ContentLoader>().LoadAsync(cancel);
        var result = await services.GetRequiredService<Reindexer>().RunAsync(services.GetRequiredService<ContentCatalogProvider>().Current, cancel);
        if (result is null)
        {
            return 1;
        }

        foreach (var message in pending)
        {
            await queue.DeleteMessageAsync(message.MessageId, message.PopReceipt, cancel);
        }

        LogDone(logger, pending.Count);
        return 0;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Re-index job: no request waiting, nothing to do")]
    private static partial void LogNothingToDo(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Re-index job starting for {Requests} queued requests (attempt {Attempt})")]
    private static partial void LogStarting(ILogger logger, int requests, long attempt);

    [LoggerMessage(Level = LogLevel.Information, Message = "Re-index job done; {Requests} requests answered")]
    private static partial void LogDone(ILogger logger, int requests);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping re-index request {MessageId} after {Attempts} attempts")]
    private static partial void LogDropped(ILogger logger, string messageId, long attempts);
}
