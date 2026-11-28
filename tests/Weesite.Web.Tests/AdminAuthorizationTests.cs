using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Weesite.Web.Tests;

/// <summary>Every /admin endpoint requires sign-in unless it says otherwise (T-0203, F-0277).</summary>
internal sealed class AdminAuthorizationTests
{
    // What answers before sign-in: signing in and out, the page for an account that isn't an
    // editor's, and the preview links apps open without signing in (T-0187).
    private static readonly string[] Anonymous = ["/admin/sign-in", "/admin/sign-out", "/admin/denied", "/admin/preview/link/{Token}"];

    [Test]
    public async Task Every_admin_endpoint_requires_sign_in_but_signing_in()
    {
        await using var site = new SiteFactory();
        using var client = site.CreateClient();
        // The static files under wwwroot/admin/ have no leading slash: public scripts and styles.
        var endpoints = site.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } route && (route == "/admin" || route.StartsWith("/admin/", StringComparison.Ordinal)))
            .ToList();

        var open = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is null && e.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0)
            .Select(e => $"{string.Join(',', e.Metadata.GetMetadata<Microsoft.AspNetCore.Routing.HttpMethodMetadata>()?.HttpMethods ?? ["*"])} {e.RoutePattern.RawText}")
            .Order(StringComparer.Ordinal)
            .ToList();
        var anonymous = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(e => e.RoutePattern.RawText!)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();

        await Assert.That(endpoints.Count).IsGreaterThan(40);
        await Assert.That(open).IsEmpty();
        await Assert.That(anonymous.All(Anonymous.Contains)).IsTrue();
    }
}
