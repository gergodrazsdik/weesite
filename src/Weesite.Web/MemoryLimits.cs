using System.Globalization;

namespace Weesite.Web;

/// <summary>
/// The memory limits the process runs under, for the startup log (F-0268): the container's, as
/// its cgroup states it, and the ceiling of the .NET heap (<c>DOTNET_GCHeapHardLimit</c>, which
/// infra/app sets). The container was restarted at its memory limit while the GC still saw room.
/// </summary>
internal static class MemoryLimits
{
    // cgroup v1 states "no limit" as the largest page-aligned 64-bit number; anything this big is none.
    private const long NoLimitV1 = 1L << 62;

    /// <summary>Reads the container's memory limit: cgroup v2, then v1.</summary>
    /// <returns>The limit in bytes, or null when there's none or it can't be read.</returns>
    public static long? Container() =>
        Read("/sys/fs/cgroup/memory.max") is { } v2 ? Parse(v2) : Read("/sys/fs/cgroup/memory/memory.limit_in_bytes") is { } v1 ? Parse(v1) : null;

    /// <summary>Gets the .NET heap's ceiling, when one is set.</summary>
    /// <returns>The ceiling in bytes, or null when the GC uses its default.</returns>
    public static long? Heap() =>
        GC.GetConfigurationVariables().GetValueOrDefault("GCHeapHardLimit") switch
        {
            ulong limit when limit > 0 => (long)Math.Min(limit, long.MaxValue),
            long limit when limit > 0 => limit,
            _ => null,
        };

    /// <summary>Reads a cgroup memory limit file's content.</summary>
    /// <param name="content">Such as <c>536870912</c>, or <c>max</c> for none.</param>
    /// <returns>The limit in bytes, or null for none.</returns>
    public static long? Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return long.TryParse(content.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes is > 0 and < NoLimitV1 ? bytes : null;
    }

    /// <summary>Says a limit in MiB, or what applies without one.</summary>
    /// <param name="bytes">The limit, or null.</param>
    /// <param name="none">What to say without one.</param>
    /// <returns>Such as <c>512 MiB</c>.</returns>
    public static string Describe(long? bytes, string none = "no limit") =>
        bytes is { } value ? string.Create(CultureInfo.InvariantCulture, $"{value / (1024 * 1024)} MiB") : none;

    private static string? Read(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
