using System.Globalization;

namespace Weesite.Content.Media;

/// <summary>
/// The <c>srcset</c> of an image in the media library: its WebP variants, smallest first, then the
/// original at its own width. Post images and the home page banner are written with it (F-0340).
/// </summary>
public static class ResponsiveImage
{
    /// <summary>Gets the image's candidates for a <c>srcset</c>.</summary>
    /// <param name="address">The original's address, such as <c>/media/1a2b3c4d5e6f-sea.jpg</c>.</param>
    /// <param name="info">The original's size and variants.</param>
    /// <returns>Each address with its width; empty when the image has no variants.</returns>
    public static IReadOnlyList<(string Address, int Width)> Candidates(string address, ImageInfo info)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(info);
        return info.Variants.Count == 0 ? [] : [.. info.Variants.Select(v => (MediaAddress.Of(v.Name), v.Width)), (address, info.Width)];
    }

    /// <summary>Gets the image's <c>srcset</c>, not yet escaped for HTML.</summary>
    /// <param name="address">The original's address.</param>
    /// <param name="info">The original's size and variants.</param>
    /// <returns>Such as <c>/media/x-480w.webp 480w, /media/x.jpg 1200w</c>; null without variants.</returns>
    public static string? SrcSet(string address, ImageInfo info) =>
        Candidates(address, info) is { Count: > 0 } candidates
            ? string.Join(", ", candidates.Select(c => c.Address + " " + c.Width.ToString(CultureInfo.InvariantCulture) + "w"))
            : null;
}
