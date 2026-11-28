namespace Weesite.Web;

/// <summary>
/// The day's salt for visitor hashes (T-0211): the page views keep it, and the visitor limits hash
/// with it too, without depending on the page views' store for it.
/// </summary>
internal interface IDaySalts
{
    /// <summary>The day's salt for visitor hashes, made on first use; every replica gets the same one.</summary>
    /// <param name="day">The day (UTC).</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>32 random bytes.</returns>
    Task<byte[]> SaltAsync(DateOnly day, CancellationToken cancellationToken);
}
