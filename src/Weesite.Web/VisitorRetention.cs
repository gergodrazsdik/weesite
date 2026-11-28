namespace Weesite.Web;

/// <summary>
/// How long what visitors do is kept (T-0211): page views and reaction events, 13 months, so a
/// month compares with the same month a year before. One place, for the analytics and the reactions.
/// </summary>
internal static class VisitorRetention
{
    /// <summary>The months kept.</summary>
    public const int Months = 13;
}
