using System.Diagnostics.CodeAnalysis;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Testcontainers.Azurite;
using TUnit.Core.Interfaces;

namespace Weesite.Web.Tests;

/// <summary>
/// Azurite for a store's contract tests (T-0218): each store's cases run against its memory
/// implementation and, through this, its Table or Blob one. One container per test class
/// (<c>[ClassDataSource&lt;ContractStorage&gt;(Shared = SharedType.PerClass)]</c>), so the class's
/// tests run one at a time (<c>[NotInParallel]</c>) and each starts from <see cref="EmptyAsync"/>.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "Created by TUnit's ClassDataSource.")]
internal sealed class ContractStorage : IAsyncInitializer, IAsyncDisposable
{
    private AzuriteContainer? _azurite;

    /// <summary>Gets the Table service.</summary>
    public TableServiceClient Tables { get; private set; } = null!;

    /// <summary>Gets the Blob service.</summary>
    public BlobServiceClient Blobs { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _azurite = await TestAzurite.StartAsync();
        Tables = new TableServiceClient(_azurite.GetConnectionString());
        Blobs = new BlobServiceClient(_azurite.GetConnectionString());
    }

    /// <summary>Deletes every row of every table and every blob, keeping the tables and containers.</summary>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Rows rather than tables: a store creates its tables once, on first use, and a new store
    /// finds them there, as it does in Azure.
    /// </remarks>
    public async Task EmptyAsync()
    {
        await foreach (var table in Tables.QueryAsync())
        {
            await TableRows.DeleteAllAsync(Tables.GetTableClient(table.Name), null, CancellationToken.None);
        }

        await foreach (var container in Blobs.GetBlobContainersAsync())
        {
            var client = Blobs.GetBlobContainerClient(container.Name);
            await foreach (var blob in client.GetBlobsAsync())
            {
                await client.DeleteBlobIfExistsAsync(blob.Name);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _azurite?.DisposeAsync() ?? ValueTask.CompletedTask;
}
