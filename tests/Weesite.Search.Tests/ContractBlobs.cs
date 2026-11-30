using System.Diagnostics.CodeAnalysis;
using Azure.Storage.Blobs;
using Testcontainers.Azurite;
using TUnit.Core.Interfaces;
using Weesite.Tests;

namespace Weesite.Search.Tests;

/// <summary>
/// Azurite's Blob service for the vector store's contract tests (T-0218), as the web tests'
/// <c>ContractStorage</c> is for theirs: one container per test class
/// (<c>[ClassDataSource&lt;ContractBlobs&gt;(Shared = SharedType.PerClass)]</c>), the class's tests
/// one at a time (<c>[NotInParallel]</c>), each from <see cref="EmptyAsync"/>.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "Created by TUnit's ClassDataSource.")]
internal sealed class ContractBlobs : IAsyncInitializer, IAsyncDisposable
{
    private AzuriteContainer? _azurite;

    /// <summary>Gets the Blob service.</summary>
    public BlobServiceClient Blobs { get; private set; } = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _azurite = await TestAzurite.StartAsync();
        Blobs = new BlobServiceClient(_azurite.GetConnectionString());
    }

    /// <summary>Deletes every blob, keeping the containers, as a store finds them in Azure.</summary>
    /// <returns>A task.</returns>
    public async Task EmptyAsync()
    {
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
