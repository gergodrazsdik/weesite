using System.Text;

namespace Weesite.Web.Admin;

/// <summary>The admin's addresses with a query (T-0213): one way to add a list's filter, tab, sort and page.</summary>
internal static class QueryUrl
{
    /// <summary>
    /// Adds parameters to an address, in order, leaving out those without a value; values are
    /// escaped. An address that has a query already gets them after it.
    /// </summary>
    /// <param name="url">The address, with or without a query; empty for a query alone.</param>
    /// <param name="parameters">The names and values; a null or blank value leaves its name out.</param>
    /// <returns>The address.</returns>
    public static string With(string url, params ReadOnlySpan<(string Name, string? Value)> parameters)
    {
        ArgumentNullException.ThrowIfNull(url);
        var result = new StringBuilder(url);
        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        foreach (var (name, value) in parameters)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            result.Append(separator).Append(name).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }

        return result.ToString();
    }
}
