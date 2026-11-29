using Weesite.Content;

namespace Weesite.Web.Admin;

/// <summary>The admin's preview address of an item, whatever its status (T-0211: for the editor tools too, not only the page).</summary>
internal static class PreviewUrls
{
    /// <summary>The preview address of an item.</summary>
    /// <param name="item">The post or page.</param>
    /// <returns>The address.</returns>
    public static string Of(ContentItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        // A special page has no slug: its file names it (T-0159).
        return item.IsSpecial
            ? $"/admin/preview/special/{Uri.EscapeDataString(Path.GetFileNameWithoutExtension(item.SourcePath))}"
            : $"/admin/preview/{(item.Kind == ContentKind.Post ? "post" : "page")}/{item.Slug}";
    }

    /// <summary>The preview address of a public item's pending changes (ADR 0013): its own, marked.</summary>
    /// <param name="item">The post or page, as the catalog has it.</param>
    /// <returns>The address.</returns>
    public static string ChangesOf(ContentItem item) => Of(item) + "?changes=1";
}
