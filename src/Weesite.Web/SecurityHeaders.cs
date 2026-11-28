using Microsoft.Net.Http.Headers;

namespace Weesite.Web;

/// <summary>
/// The security headers every response gets (brief, Security hardening; T-0053): a strict
/// Content Security Policy with no inline scripts or styles, <c>nosniff</c>, a referrer policy,
/// a minimal permissions policy, and no framing. HSTS comes from <c>UseHsts</c> on HTTPS.
/// </summary>
internal static class SecurityHeaders
{
    /// <summary>The policy of every page: everything from this site, images also as <c>data:</c> URLs.</summary>
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; object-src 'none'; " +
        "base-uri 'self'; form-action 'self'; frame-ancestors 'none'";

    /// <summary>
    /// The sign-in page's policy: its form posts here and is redirected to the identity providers,
    /// and browsers check <c>form-action</c> against that redirect too.
    /// </summary>
    public const string SignInContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; object-src 'none'; " +
        "base-uri 'self'; form-action 'self' https://login.microsoftonline.com https://accounts.google.com; frame-ancestors 'none'";

    /// <summary>
    /// The page policy with one more <c>form-action</c> source: the OAuth consent page's form is
    /// redirected to the app that asked (ADR 0007).
    /// </summary>
    /// <param name="source">An origin such as <c>http://127.0.0.1:33418</c>, or a scheme such as <c>cursor:</c>.</param>
    /// <returns>The policy.</returns>
    public static string WithFormAction(string source)
    {
        ArgumentException.ThrowIfNullOrEmpty(source);
        if (source.Any(c => char.IsWhiteSpace(c) || c is ';' or ','))
        {
            throw new ArgumentException("Not a CSP source.", nameof(source));
        }

        return ContentSecurityPolicy.Replace("form-action 'self'", "form-action 'self' " + source, StringComparison.Ordinal);
    }

    /// <summary>Features no page uses.</summary>
    public const string PermissionsPolicy =
        "camera=(), microphone=(), geolocation=(), payment=(), usb=(), browsing-topics=()";

    /// <summary>Adds the headers to every response.</summary>
    /// <param name="app">The app.</param>
    public static void UseSecurityHeaders(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            var headers = context.Response.Headers;

            // With the import map's hash: the map is the one inline script (T-0225).
            headers[HeaderNames.ContentSecurityPolicy] = context.RequestServices.GetRequiredService<ModuleMap>().Allow(IsSignIn(context.Request.Path)
                ? SignInContentSecurityPolicy
                : ContentSecurityPolicy);
            headers[HeaderNames.XContentTypeOptions] = "nosniff";
            headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
            headers["Permissions-Policy"] = PermissionsPolicy;

            // A page another site opens can't reach back into this one through window.opener, nor
            // this one into it (T-0122). Sign-in redirects rather than opening a window.
            headers["Cross-Origin-Opener-Policy"] = "same-origin";
            await next(context);
        });

    // The sign-in page, with or without the trailing slash routing ignores (F-0246).
    private static bool IsSignIn(PathString path) =>
        path.Value is { } value && value.TrimEnd('/').Equals("/admin/sign-in", StringComparison.OrdinalIgnoreCase);
}
