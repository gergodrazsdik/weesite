using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Weesite.Content;

namespace Weesite.Web.Admin;

/// <summary>
/// Sign-in for <c>/admin</c> (brief, Editor and authentication; ADR 0004): OpenID Connect with
/// Microsoft (personal and work accounts) and Google, then a cookie. A provider is on only when
/// its client ID and secret are configured (from the environment's Key Vault in Azure, which
/// loads in the background: T-0192). Only allowlisted, verified email addresses get in.
/// </summary>
internal static partial class SignIn
{
    /// <summary>The Microsoft provider's scheme name.</summary>
    public const string Microsoft = "Microsoft";

    /// <summary>The Google provider's scheme name.</summary>
    public const string Google = "Google";

    /// <summary>
    /// The sign-in cookie's name outside Development: <c>__Host-</c> makes browsers keep it only
    /// when it's Secure, for this host alone and the whole path, so no subdomain can set or
    /// replace it (T-0122).
    /// </summary>
    public const string CookieName = "__Host-weesite.auth";

    /// <summary>The cookie's name in Development, served over plain HTTP, where <c>__Host-</c> cookies are refused.</summary>
    public const string DevelopmentCookieName = "weesite.auth";

    /// <summary>The tenant of personal Microsoft accounts, whose email addresses Microsoft verifies.</summary>
    public const string ConsumerTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";

    /// <summary>Gets the configured providers, in the order the sign-in page shows them.</summary>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The scheme names of the providers with a client ID and secret.</returns>
    public static IReadOnlyList<string> ConfiguredProviders(IConfiguration configuration) =>
        [.. new[] { Microsoft, Google }
            .Where(p => !string.IsNullOrWhiteSpace(configuration[$"Authentication:{p}:ClientId"])
                && !string.IsNullOrWhiteSpace(configuration[$"Authentication:{p}:ClientSecret"]))];

    /// <summary>Adds the cookie, the configured providers and the editor policies.</summary>
    /// <param name="builder">The app builder.</param>
    public static void AddEditorSignIn(this WebApplicationBuilder builder)
    {
        var configuration = (IConfiguration)builder.Configuration;
        builder.Services.AddSingleton<ConfiguredAdmins>();
        builder.Services.AddSingleton<IEditorDirectory, EditorDirectory>();
        builder.Services.AddSingleton<EditorChanges>();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddMemoryCache();

        var auth = builder.Services.AddAuthentication(EditorClaims.Scheme)
            .AddCookie(EditorClaims.Scheme, options =>
            {
                options.Cookie.Name = builder.Environment.IsDevelopment() ? DevelopmentCookieName : CookieName;
                options.Cookie.Path = "/";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                // Always Secure outside Development, rather than as the request came in: behind
                // the ingress that rests on X-Forwarded-Proto being right (T-0122).
                options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.ExpireTimeSpan = TimeSpan.FromHours(8);
                options.SlidingExpiration = true;
                options.LoginPath = "/admin/sign-in";
                options.AccessDeniedPath = "/admin/forbidden";
                options.ReturnUrlParameter = "returnUrl";

                // A removed editor is signed out, and a changed role applies, within RoleRecheck.
                options.Events.OnValidatePrincipal = RecheckRoleAsync;
            });

        // Both providers, whether or not their clients are configured yet: in Azure they come with
        // the Key Vault secrets, in the background (T-0192). AddProvidersWhenConfigured holds their
        // schemes back until then, and adds only those with a client ID and secret.
        foreach (var provider in new[] { Microsoft, Google })
        {
            auth.AddOpenIdConnect(provider, provider, options => Configure(options, provider, configuration));
        }

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(EditorClaims.EditorPolicy, p => p.RequireRole(nameof(EditorRole.Admin), nameof(EditorRole.Author)))
            .AddPolicy(EditorClaims.AdminPolicy, p => p.RequireRole(nameof(EditorRole.Admin)));
    }

    /// <summary>
    /// Holds the providers' schemes back until the secrets are in, then adds those with a client ID
    /// and secret (T-0192). A scheme without its client would fail every request: the
    /// authentication middleware sets up each remote scheme's handler on each request, to see
    /// whether it's the scheme's callback, and that checks the client ID. Call it after building,
    /// before the first request.
    /// </summary>
    /// <param name="app">The app, just built.</param>
    public static void AddProvidersWhenConfigured(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var schemes = app.Services.GetRequiredService<IAuthenticationSchemeProvider>();
        var held = new List<AuthenticationScheme>();
        foreach (var provider in new[] { Microsoft, Google })
        {
            if (schemes.GetSchemeAsync(provider).GetAwaiter().GetResult() is { } scheme)
            {
                held.Add(scheme);
                schemes.RemoveScheme(provider);
            }
        }

        var configuration = app.Configuration;
        app.Services.GetRequiredService<SecretsGate>().OnLoaded(() =>
        {
            var configured = ConfiguredProviders(configuration);
            foreach (var scheme in held.Where(s => configured.Contains(s.Name)))
            {
                schemes.TryAddScheme(scheme);
            }
        });
    }

    /// <summary>
    /// Gets the email address a provider vouches for: Google's when <c>email_verified</c> is true;
    /// Microsoft's for personal accounts, and for work accounts only from trusted tenants
    /// (<c>Authentication:Microsoft:TrustedTenants</c>), because any tenant can put any address
    /// in its users' email claim.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="user">The user from the ID token.</param>
    /// <param name="trustedTenants">Microsoft tenants whose email claims are trusted.</param>
    /// <returns>The verified address, or null.</returns>
    public static string? VerifiedEmail(string provider, ClaimsPrincipal user, IReadOnlySet<string> trustedTenants)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(trustedTenants);
        var email = user.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            return null;
        }

        return provider switch
        {
            Google when string.Equals(user.FindFirst("email_verified")?.Value, "true", StringComparison.OrdinalIgnoreCase) => email,
            Microsoft when user.FindFirst("tid")?.Value is { } tenant
                && (tenant == ConsumerTenant || trustedTenants.Contains(tenant)) => email,
            _ => null,
        };
    }

    /// <summary>
    /// Says why <see cref="VerifiedEmail"/> found no address, for the log: which check failed,
    /// without the address. A work account's tenant ID is named, since that's what
    /// <c>Authentication:Microsoft:TrustedTenants</c> takes.
    /// </summary>
    /// <param name="provider">The provider.</param>
    /// <param name="user">The user from the ID token.</param>
    /// <returns>The reason.</returns>
    public static string UnverifiedReason(string provider, ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var email = user.FindFirst("email")?.Value;
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@', StringComparison.Ordinal))
        {
            return "the provider sent no email address";
        }

        if (provider != Microsoft)
        {
            return "the provider hasn't verified the email address";
        }

        return user.FindFirst("tid")?.Value is { } tenant
            ? $"the work or school account's tenant {tenant} isn't in Authentication:Microsoft:TrustedTenants"
            : "the token names no tenant";
    }

    /// <summary>
    /// Validates the issuer of a token from Microsoft's multi-tenant endpoint: it must name the
    /// tenant in the token's own <c>tid</c> claim.
    /// </summary>
    /// <param name="issuer">The token's issuer.</param>
    /// <param name="token">The token.</param>
    /// <returns>The issuer.</returns>
    public static string ValidateMicrosoftIssuer(string issuer, SecurityToken token)
    {
        var tenant = (token as JsonWebToken)?.TryGetPayloadValue<string>("tid", out var tid) == true ? tid : null;
        if (tenant is not null && string.Equals(issuer, $"https://login.microsoftonline.com/{tenant}/v2.0", StringComparison.Ordinal))
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException($"Issuer '{issuer}' doesn't match the token's tenant.");
    }

    private static void Configure(OpenIdConnectOptions options, string provider, IConfiguration configuration)
    {
        options.SignInScheme = EditorClaims.Scheme;
        options.ClientId = configuration[$"Authentication:{provider}:ClientId"];
        options.ClientSecret = configuration[$"Authentication:{provider}:ClientSecret"];
        options.ResponseType = "code";
        options.UsePkce = true;
        options.MapInboundClaims = false;
        options.SaveTokens = false;
        options.GetClaimsFromUserInfoEndpoint = false;
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("email");
        options.Scope.Add("profile");
        options.CallbackPath = provider == Microsoft ? "/signin-microsoft" : "/signin-google";
        options.AccessDeniedPath = "/admin/sign-in";

        // The provider's account chooser every time: otherwise a browser signed in to one account
        // goes straight through, and switching to another one means signing out of the provider.
        options.Prompt = "select_account";

        if (provider == Microsoft)
        {
            options.Authority = "https://login.microsoftonline.com/common/v2.0";
            options.TokenValidationParameters.IssuerValidator = (issuer, token, _) => ValidateMicrosoftIssuer(issuer, token);
        }
        else
        {
            options.Authority = "https://accounts.google.com";
        }

        var trustedTenants = (configuration["Authentication:Microsoft:TrustedTenants"] ?? "")
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        options.Events.OnTokenValidated = async context =>
        {
            var services = context.HttpContext.RequestServices;
            var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger("Weesite.SignIn");
            var user = context.Principal!;
            var subject = user.FindFirst("oid")?.Value ?? user.FindFirst("sub")?.Value ?? "";
            var email = VerifiedEmail(provider, user, trustedTenants);
            var role = email is null ? null : await services.GetRequiredService<IEditorDirectory>().FindRoleAsync(email, context.HttpContext.RequestAborted);
            var audit = services.GetRequiredService<IAuditLog>();
            var now = services.GetRequiredService<TimeProvider>().GetUtcNow();
            if (email is null || role is null || subject.Length == 0)
            {
                // Not an editor: the address isn't recorded, only that someone tried and which
                // check failed, so a maintainer can tell an untrusted tenant from a missing admin.
                var reason = email is null ? UnverifiedReason(provider, user)
                    : role is null ? "the address isn't on the site's list of editors"
                    : "the token has no subject";
                LogDenied(logger, provider, reason);
                await audit.WriteAsync(new AuditEntry(now, "(not an editor)", AuditActions.SignInRefused, provider), context.HttpContext.RequestAborted);
                context.HandleResponse();
                context.Response.Redirect("/admin/denied");
                return;
            }

            LogSignedIn(logger, provider, role.Value);
            await audit.WriteAsync(new AuditEntry(now, email, AuditActions.SignIn, provider), context.HttpContext.RequestAborted);
            await EnsureProfileAsync(services.GetRequiredService<AuthorProfiles>(), email, user.FindFirst("name")?.Value, context.HttpContext.RequestAborted);
            context.Principal = EditorClaims.Principal(provider, subject, email, user.FindFirst("name")?.Value, role.Value, now);

            // This browser's page views aren't counted from now on, signed in or not.
            EditorMarker.Mark(context.HttpContext);
        };

        options.Events.OnRemoteFailure = context =>
        {
            context.HandleResponse();
            context.Response.Redirect("/admin/sign-in?error=failed");
            return Task.CompletedTask;
        };
    }

    /// <summary>
    /// Gives an editor without a profile one at their first sign-in, named as the provider names
    /// them (F-0088): their posts then have a byline straight away, as the profile page says. A
    /// profile they saved is never changed; without a name from the provider, nothing is created.
    /// </summary>
    /// <param name="profiles">The profiles.</param>
    /// <param name="email">The editor's address.</param>
    /// <param name="name">The name the provider gave, if any.</param>
    /// <param name="cancellationToken">Stops the save.</param>
    /// <returns>A task.</returns>
    internal static async Task EnsureProfileAsync(AuthorProfiles profiles, string email, string? name, CancellationToken cancellationToken)
    {
        var id = EditorRights.AuthorId(email);
        name = name?.Trim();

        // A name that's an email address would put the address in a public byline (F-0092).
        if (string.IsNullOrEmpty(name) || name.Contains('@', StringComparison.Ordinal) || await profiles.FindAsync(id, cancellationToken) is not null)
        {
            return;
        }

        await profiles.SaveAsync(new Author { Id = id, Name = name.Length > ProfileForm.MaxName ? name[..ProfileForm.MaxName].TrimEnd() : name }, cancellationToken);
    }

    /// <summary>How long a signed-in editor's role is trusted before it's looked up again.</summary>
    internal static readonly TimeSpan RoleRecheck = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The longest a sign-in lasts, however active the editor is: then they sign in with their
    /// provider again (T-0122). The cookie also ends after eight idle hours.
    /// </summary>
    internal static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(7);

    /// <summary>The cache key of an editor's current role and session end.</summary>
    /// <param name="email">The address.</param>
    /// <returns>The key.</returns>
    internal static string RoleCacheKey(string email) => "editor-role:" + ConfiguredAdmins.Normalize(email);

    // Looks the editor up again (cached for RoleRecheck): signs them out when they're no longer on
    // the list, when the sign-in is older than SessionLifetime, or when they ended all their
    // sessions after signing in; and updates the cookie when their role changed. While the secrets
    // load, a request that doesn't wait for them is a visitor's.
    internal static async Task RecheckRoleAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var email = principal?.FindFirst(ClaimTypes.Email)?.Value;
        var signedInAt = principal is null ? null : EditorClaims.SignedInTime(principal);
        var services = context.HttpContext.RequestServices;
        var now = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
        if (principal is null || email is null || signedInAt is not { } since || now - since > SessionLifetime)
        {
            await RejectAsync(context);
            return;
        }

        // The configured admins come with the Key Vault secrets (T-0192). Outside the paths that
        // wait for them, the role can't be checked until they're in, and waiting would hold every
        // page up, then answer 500 (F-0317). So such a request is served as a visitor's, the cookie
        // kept and nothing cached: trusted unchecked, a removed editor could still moderate
        // comments on the public pages while Key Vault was failing.
        if (services.GetService<SecretsGate>() is { IsLoaded: false } && !SecretsGate.Needs(context.HttpContext.Request.Path))
        {
            context.RejectPrincipal();
            return;
        }

        var check = await FindStatusAsync(services.GetRequiredService<IMemoryCache>(), services.GetRequiredService<IEditorDirectory>(), email, context.HttpContext.RequestAborted);

        if (check.Role is not { } current || check.SessionsEnded >= since)
        {
            await RejectAsync(context);
        }
        else if (!principal.IsInRole(current.ToString()))
        {
            var id = principal.FindFirst(ClaimTypes.NameIdentifier)!.Value;
            var separator = id.IndexOf(':', StringComparison.Ordinal);
            context.ReplacePrincipal(EditorClaims.Principal(
                principal.FindFirst(EditorClaims.Provider)?.Value ?? id[..separator],
                id[(separator + 1)..],
                email,
                principal.Identity?.Name,
                current,
                since));
            context.ShouldRenew = true;
        }
    }

    private static async Task RejectAsync(CookieValidatePrincipalContext context)
    {
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(EditorClaims.Scheme);
    }

    /// <summary>
    /// Looks up an editor's role and when they last ended all their sessions, cached for
    /// <see cref="RoleRecheck"/> under <see cref="RoleCacheKey"/>. The sign-in cookie's check and the
    /// MCP bearer handler both use it, so the cached value has one type (T-0122: with two, the second
    /// reader's cast failed and the request ended in a 500).
    /// </summary>
    /// <param name="cache">The cache.</param>
    /// <param name="directory">The editors.</param>
    /// <param name="email">The editor's address.</param>
    /// <param name="cancellationToken">Stops the lookup.</param>
    /// <returns>The role (null when no longer an editor) and the time.</returns>
    internal static async Task<EditorStatus> FindStatusAsync(IMemoryCache cache, IEditorDirectory directory, string email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(directory);
        return (await cache.GetOrCreateAsync(RoleCacheKey(email), async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = RoleRecheck;
            var role = await directory.FindRoleAsync(email, cancellationToken);
            return new EditorStatus(role, role is null ? null : await directory.FindSessionsEndedAsync(email, cancellationToken));
        }))!;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sign-in with {Provider} refused: {Reason}")]
    private static partial void LogDenied(ILogger logger, string provider, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Signed in with {Provider} as {Role}")]
    private static partial void LogSignedIn(ILogger logger, string provider, EditorRole role);
}
