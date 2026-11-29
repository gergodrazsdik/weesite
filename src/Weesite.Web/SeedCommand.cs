using Weesite.Content;
using Weesite.Content.Sources;
using Weesite.ServiceDefaults;
using Weesite.Web.Admin;

namespace Weesite.Web;

/// <summary>
/// <c>seed &lt;directory&gt;</c> (T-0128): uploads a seed directory, such as the repository's
/// <c>seed/</c>, into the storage account named by the <c>blobs</c> connection, then bumps the
/// version marker so running replicas load it, and asks the re-index job to embed it. The seed
/// workflow runs it against test; the image no longer carries the seed. It restores the sample
/// site: files deleted in the editor come back, files changed in the editor are kept, and unchanged
/// ones aren't written again (<see cref="ContentSeeder"/>, F-0295), so it can run as often as needed.
/// </summary>
internal static partial class SeedCommand
{
    /// <summary>
    /// Adds the command's services: the content, without the web app's hosted services, and the
    /// re-index queue (T-0212). The host starts for the telemetry alone, without which nothing
    /// would reach Application Insights (F-0264).
    /// </summary>
    /// <param name="builder">The command's host builder.</param>
    public static void Configure(HostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddServiceDefaults();
        builder.AddAzureBlobServiceClient("blobs");
        builder.AddAzureQueueServiceClient("queues");
        builder.Services.AddContentFromBlobs();
        builder.Services.AddSingleton<QueueReindexRequests>();
    }

    /// <summary>Runs the command.</summary>
    /// <param name="directory">The seed directory.</param>
    /// <param name="args">The rest of the command line.</param>
    /// <returns>The exit code.</returns>
    public static async Task<int> RunAsync(string directory, string[] args)
    {
        // Relative to where the process started, which isn't always where it was asked from: the
        // log names the full path.
        directory = Path.GetFullPath(directory);
        var builder = Host.CreateApplicationBuilder(args);
        Configure(builder);
        using var host = builder.Build();
        var services = host.Services;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Weesite.SeedCommand");
        var cancel = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        await using var started = await host.StartForTelemetryAsync(cancel);
        if (!Directory.Exists(directory))
        {
            LogMissing(logger, directory);
            return 2;
        }

        await services.GetRequiredService<ContentSeeder>().SeedAsync(directory, cancel);
        await services.GetRequiredService<IContentStore>().BumpVersionAsync(cancel);
        await services.GetRequiredService<QueueReindexRequests>().SendAsync("seed workflow", cancel);
        LogDone(logger, directory);
        return 0;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "No seed directory at {Directory}")]
    private static partial void LogMissing(ILogger logger, string directory);

    [LoggerMessage(Level = LogLevel.Information, Message = "Seeded {Directory} and asked for a re-embed")]
    private static partial void LogDone(ILogger logger, string directory);
}
