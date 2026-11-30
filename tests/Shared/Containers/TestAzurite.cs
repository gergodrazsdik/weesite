using Testcontainers.Azurite;

namespace Weesite.Tests;

/// <summary>
/// The Azurite container the storage tests run against; linked into the test projects that use
/// Testcontainers. The image is pinned here, once.
/// </summary>
internal static class TestAzurite
{
    /// <summary>
    /// The Azurite image, by tag and digest: a tag can be moved, a digest can't. Keep both in step
    /// with the AppHost's emulator (<c>crane digest &lt;image&gt;:&lt;tag&gt;</c> gives the digest).
    /// </summary>
    public const string Image = "mcr.microsoft.com/azure-storage/azurite:3.38.0@sha256:c26024d62bf4a5b88a40968afd217234c00e1fc9a4790dc6105d1ca7979f6eec";

    /// <summary>Creates a container, not started.</summary>
    /// <returns>The container.</returns>
    /// <remarks>
    /// The Azure Storage SDKs send their newest service version, which Azurite often accepts only a
    /// release later (Azure.Storage.Blobs 12.30 sends 2026-10-06, which Azurite 3.37.0 refused and
    /// 3.38.0 knows). The tests don't depend on what a new version adds, so Azurite skips the check.
    /// </remarks>
    public static AzuriteContainer Create() =>
        new AzuriteBuilder(Image).WithCommand("--skipApiVersionCheck").Build();

    /// <summary>Creates and starts a container, again on a new one while its port clashes (F-0285, F-0328).</summary>
    /// <returns>The container, started; the caller disposes it.</returns>
    public static Task<AzuriteContainer> StartAsync() => ContainerStarts.StartNewAsync(Create);
}

/// <summary>
/// Starting a test container, again when rootless Podman gave it a host port already in use (F-0285):
/// two containers started at once can be handed the same random port ("rootlessport listen tcp
/// :34331: bind: address already in use"). The port is chosen when the container is created, so a
/// try starts a new container, not the same one again (F-0328).
/// </summary>
internal static class ContainerStarts
{
    private const int Attempts = 3;

    /// <summary>Creates and starts a container, a new one up to three times while its port clashes.</summary>
    /// <typeparam name="T">The container's type.</typeparam>
    /// <param name="create">Creates the container, not started.</param>
    /// <returns>The container, started; the caller disposes it.</returns>
    public static async Task<T> StartNewAsync<T>(Func<T> create)
        where T : DotNet.Testcontainers.Containers.IContainer
    {
        ArgumentNullException.ThrowIfNull(create);
        for (var attempt = 1; ; attempt++)
        {
            var container = create();
            try
            {
                await container.StartAsync();
                return container;
            }
            catch (Exception ex) when (attempt < Attempts && IsPortClash(ex))
            {
                await container.DisposeAsync();
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
            catch
            {
                await container.DisposeAsync();
                throw;
            }
        }
    }

    // The clash as Podman reports it, wrapped or not.
    private static bool IsPortClash(Exception ex) =>
        ex.ToString().Contains("address already in use", StringComparison.Ordinal);
}
