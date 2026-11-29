using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>Helpers for factories with the test sign-in.</summary>
internal static class TestAuth
{
    /// <summary>Gets a factory whose requests authenticate with <see cref="TestAuthHandler"/>.</summary>
    /// <param name="factory">The site.</param>
    /// <returns>The factory.</returns>
    public static WebApplicationFactory<Program> WithTestSignIn(this SiteFactory factory) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddTestSignIn()));

    /// <summary>Builds a request as a signed-in editor.</summary>
    /// <param name="path">The path.</param>
    /// <param name="role">The editor's role.</param>
    /// <returns>The request.</returns>
    public static HttpRequestMessage As(string path, EditorRole role)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, new Uri(path, UriKind.Relative));
        request.Headers.Add("X-Test-Role", role.ToString());
        return request;
    }
}
