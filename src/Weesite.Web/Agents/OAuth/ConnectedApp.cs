namespace Weesite.Web.Agents.OAuth;

/// <summary>A connected app: a grant, as Your profile and Editors list it (T-0211: the token service's own type, not a page's).</summary>
/// <param name="Id">The grant's ID.</param>
/// <param name="ClientName">The app's name.</param>
/// <param name="Email">The editor who allowed it.</param>
/// <param name="Access">What it may do: the resource name of its label.</param>
/// <param name="CreatedAt">When it was allowed.</param>
/// <param name="UsedAt">When it last refreshed its access.</param>
/// <param name="ClientId">The app's client ID: the address of its metadata document, or the ID it registered with.</param>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Maintainability", "CA1515", Justification = "A Razor component's parameter, so public.")]
public sealed record ConnectedApp(string Id, string ClientName, string Email, string Access, DateTimeOffset CreatedAt, DateTimeOffset UsedAt, string? ClientId = null);
