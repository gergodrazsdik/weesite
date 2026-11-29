using Microsoft.AspNetCore.Mvc.Testing;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// Requests as a signed-in editor and form posts as a page sends them (T-0216): one copy, imported
/// with <c>using static</c> in every test file (the project's global usings).
/// </summary>
internal static class TestRequests
{
    /// <summary>Gets a client signed in as an editor (<see cref="TestSignIn"/>), following no redirects.</summary>
    /// <param name="factory">The app, with the test sign-in.</param>
    /// <param name="role">The editor's role.</param>
    /// <returns>The client.</returns>
    public static HttpClient Client(WebApplicationFactory<Program> factory, EditorRole role = EditorRole.Admin)
    {
        ArgumentNullException.ThrowIfNull(factory);
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Test-Role", role.ToString());
        return client;
    }

    /// <summary>Gets a client signed in as an admin.</summary>
    /// <param name="factory">The app, with the test sign-in.</param>
    /// <returns>The client.</returns>
    public static HttpClient AdminClient(WebApplicationFactory<Program> factory) => Client(factory, EditorRole.Admin);

    /// <summary>Posts a form the way its page does: with the antiforgery token from the page's own form.</summary>
    /// <param name="client">The client.</param>
    /// <param name="path">Where the form posts.</param>
    /// <param name="page">The page's HTML, for its token.</param>
    /// <param name="fields">The fields.</param>
    /// <returns>The response.</returns>
    public static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string path, string page, params (string Name, string Value)[] fields)
    {
        ArgumentNullException.ThrowIfNull(client);
        var token = Forms.Token().Match(page).Groups[1].Value;
        using var form = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)), new("__RequestVerificationToken", token)]);
        return await client.PostAsync(new Uri(path, UriKind.Relative), form);
    }
}
