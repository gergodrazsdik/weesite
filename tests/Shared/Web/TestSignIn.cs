using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Weesite.Web.Admin;

namespace Weesite.Tests;

/// <summary>
/// Signs in a fake editor for tests (brief, Testing): a request with an <c>X-Test-Role</c> header
/// (<c>Admin</c> or <c>Author</c>) is that editor; without it, nobody is. Linked into both web
/// test projects (T-0216).
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "Created by the authentication middleware.")]
internal sealed class TestAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Role", out var value) || !Enum.TryParse<EditorRole>(value, out var role))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var principal = EditorClaims.Principal("Test", "test-user", "editor@example.com", "Test Editor", role);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
    }
}

/// <summary>Registers <see cref="TestAuthHandler"/> as the scheme requests authenticate with.</summary>
internal static class TestSignIn
{
    /// <summary>Adds the test sign-in, before the app's own schemes are asked.</summary>
    /// <param name="services">The app's services.</param>
    /// <returns>The same services.</returns>
    public static IServiceCollection AddTestSignIn(this IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, null);
        return services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = TestAuthHandler.SchemeName);
    }
}
