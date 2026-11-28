using System.Security.Claims;
using ModelContextProtocol;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Agents;

/// <summary>
/// The editor an editor MCP request acts for, and the app acting (T-0206): one guard and one audit
/// format for the editor tools, the comment tools and the uploads.
/// </summary>
internal static class EditorPrincipal
{
    /// <summary>
    /// Gets the editor a request's bearer token belongs to. Never a cookie's editor: the tools run on
    /// the editor endpoint alone, and this keeps it so even for a tool left off its list, which
    /// <c>/mcp</c> would otherwise run under a signed-in editor's cookie (T-0122).
    /// </summary>
    /// <param name="context">The request, if any.</param>
    /// <returns>The editor.</returns>
    /// <exception cref="McpException">No bearer token's editor: "Not signed in."</exception>
    public static ClaimsPrincipal From(HttpContext? context) =>
        context?.User is { Identity.IsAuthenticated: true } user && user.HasClaim(c => c.Type == EditorBearerHandler.GrantClaim)
            ? user
            : throw new McpException("Not signed in.");

    /// <summary>Gets the app's name, as it gave it when it registered, or "an app".</summary>
    /// <param name="user">The editor the app acts for.</param>
    /// <returns>The name.</returns>
    public static string App(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.FindFirstValue(EditorBearerHandler.ClientClaim) ?? "an app";
    }

    /// <summary>Gets an audit entry's target: what changed, and the app that changed it.</summary>
    /// <param name="user">The editor the app acts for.</param>
    /// <param name="target">What changed, such as a path.</param>
    /// <returns>Such as <c>posts/hello.md (via Claude)</c>.</returns>
    public static string Via(ClaimsPrincipal user, string target) => $"{target} (via {App(user)})";
}
