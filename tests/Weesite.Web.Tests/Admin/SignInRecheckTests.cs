using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// The sign-in cookie's role check (F-0118): every other test signs in through a stand-in, so the
/// real cookie path had none.
/// </summary>
internal sealed class SignInRecheckTests
{
    [Test]
    public async Task A_removed_editor_s_cookie_is_rejected_and_signed_out()
    {
        var (context, auth) = Context(EditorRole.Admin, found: null);

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsNull();
        await Assert.That(auth.SignedOut).IsEqualTo(EditorClaims.Scheme);
    }

    [Test]
    public async Task A_demoted_admin_s_cookie_is_replaced_with_the_author_role()
    {
        var (context, auth) = Context(EditorRole.Admin, found: EditorRole.Author);

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal!.IsInRole(nameof(EditorRole.Author))).IsTrue();
        await Assert.That(context.Principal!.IsInRole(nameof(EditorRole.Admin))).IsFalse();
        await Assert.That(context.Principal!.FindFirst(ClaimTypes.Email)?.Value).IsEqualTo("editor@example.com");
        await Assert.That(context.ShouldRenew).IsTrue();
        await Assert.That(auth.SignedOut).IsNull();
    }

    [Test]
    public async Task An_unchanged_role_keeps_the_cookie_as_it_is()
    {
        var (context, _) = Context(EditorRole.Author, found: EditorRole.Author);
        var before = context.Principal;

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsSameReferenceAs(before);
        await Assert.That(context.ShouldRenew).IsFalse();
    }

    [Test]
    public async Task A_cookie_without_its_sign_in_time_is_rejected()
    {
        var (context, auth) = Context(EditorRole.Author, found: EditorRole.Author, signedIn: false);

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsNull();
        await Assert.That(auth.SignedOut).IsEqualTo(EditorClaims.Scheme);
    }

    [Test]
    public async Task A_sign_in_older_than_the_session_lifetime_is_rejected()
    {
        var (context, auth) = Context(EditorRole.Author, found: EditorRole.Author, signedInAgo: SignIn.SessionLifetime + TimeSpan.FromMinutes(1));

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsNull();
        await Assert.That(auth.SignedOut).IsEqualTo(EditorClaims.Scheme);
    }

    [Test]
    public async Task Ending_all_sessions_after_the_sign_in_rejects_the_cookie()
    {
        var (context, auth) = Context(EditorRole.Author, found: EditorRole.Author, signedInAgo: TimeSpan.FromHours(2), sessionsEndedAgo: TimeSpan.FromHours(1));

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsNull();
        await Assert.That(auth.SignedOut).IsEqualTo(EditorClaims.Scheme);
    }

    [Test]
    public async Task A_sign_in_after_the_sessions_ended_is_kept()
    {
        var (context, auth) = Context(EditorRole.Author, found: EditorRole.Author, signedInAgo: TimeSpan.FromHours(1), sessionsEndedAgo: TimeSpan.FromHours(2));
        var before = context.Principal;

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsSameReferenceAs(before);
        await Assert.That(auth.SignedOut).IsNull();
    }

    [Test]
    public async Task A_changed_role_keeps_the_sign_in_time()
    {
        var (context, _) = Context(EditorRole.Admin, found: EditorRole.Author);
        var signedIn = EditorClaims.SignedInTime(context.Principal!);

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(EditorClaims.SignedInTime(context.Principal!)).IsEqualTo(signedIn);
    }

    [Test]
    public async Task While_the_secrets_load_a_public_page_serves_the_editor_as_a_visitor()
    {
        // F-0317: the role check reached the configured admins, which wait for the secrets, so a
        // signed-in editor's every public page waited up to 30 s and then answered 500.
        using var configuration = new ConfigurationManager();
        var never = new TaskCompletionSource<IReadOnlyDictionary<string, string?>>();
        ((IConfigurationBuilder)configuration).Add(new BackgroundSecrets(_ => never.Task));
        var gate = new SecretsGate(configuration);
        var directory = new Unavailable();
        var (context, auth) = Context(EditorRole.Admin, found: null, gate: gate, directory: directory, path: "/blog");

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(gate.IsLoaded).IsFalse();
        await Assert.That(context.Principal).IsNull();
        await Assert.That(auth.SignedOut).IsNull();
        await Assert.That(directory.Lookups).IsEqualTo(0);
        await Assert.That(context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>().TryGetValue(SignIn.RoleCacheKey("editor@example.com"), out _)).IsFalse();
    }

    [Test]
    public async Task Once_the_secrets_are_in_a_public_page_checks_the_role_again()
    {
        using var configuration = new ConfigurationManager();
        var source = new BackgroundSecrets(_ => Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?>()));
        ((IConfigurationBuilder)configuration).Add(source);
        await source.Loaded;
        var gate = new SecretsGate(configuration);
        await gate.WhenLoadedAsync(CancellationToken.None);
        var (context, _) = Context(EditorRole.Author, found: EditorRole.Author, gate: gate, path: "/blog");
        var before = context.Principal;

        await SignIn.RecheckRoleAsync(context);

        await Assert.That(context.Principal).IsSameReferenceAs(before);
    }

    private static (CookieValidatePrincipalContext Context, RecordingAuthentication Auth) Context(EditorRole signedInAs, EditorRole? found, bool signedIn = true, TimeSpan? signedInAgo = null, TimeSpan? sessionsEndedAgo = null, SecretsGate? gate = null, IEditorDirectory? directory = null, string path = "/admin")
    {
        var now = DateTimeOffset.UtcNow;
        var auth = new RecordingAuthentication();
        var collection = new ServiceCollection()
            .AddMemoryCache()
            .AddSingleton(directory ?? new Directory(found, now - sessionsEndedAgo))
            .AddSingleton<IAuthenticationService>(auth);
        if (gate is not null)
        {
            collection.AddSingleton(gate);
        }

        var services = collection.BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        http.Request.Path = path;
        var principal = EditorClaims.Principal("google", "123", "editor@example.com", "Editor", signedInAs, signedIn ? now - (signedInAgo ?? TimeSpan.FromMinutes(5)) : null);
        var ticket = new AuthenticationTicket(principal, EditorClaims.Scheme);
        var scheme = new AuthenticationScheme(EditorClaims.Scheme, null, typeof(CookieAuthenticationHandler));
        return (new CookieValidatePrincipalContext(http, scheme, new CookieAuthenticationOptions(), ticket), auth);
    }

    private sealed class Directory(EditorRole? role, DateTimeOffset? sessionsEnded) : IEditorDirectory
    {
        public Task<EditorRole?> FindRoleAsync(string email, CancellationToken cancellationToken) => Task.FromResult(role);

        public Task<DateTimeOffset?> FindSessionsEndedAsync(string email, CancellationToken cancellationToken) => Task.FromResult(sessionsEnded);
    }

    // The configured admins when the secrets don't come in time.
    private sealed class Unavailable : IEditorDirectory
    {
        private int _lookups;

        public int Lookups => Volatile.Read(ref _lookups);

        public Task<EditorRole?> FindRoleAsync(string email, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _lookups);
            throw new SecretsUnavailableException();
        }

        public Task<DateTimeOffset?> FindSessionsEndedAsync(string email, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _lookups);
            throw new SecretsUnavailableException();
        }
    }

    private sealed class RecordingAuthentication : IAuthenticationService
    {
        public string? SignedOut { get; private set; }

        public Task<AuthenticateResult> AuthenticateAsync(HttpContext context, string? scheme) => Task.FromResult(AuthenticateResult.NoResult());

        public Task ChallengeAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task ForbidAsync(HttpContext context, string? scheme, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignInAsync(HttpContext context, string? scheme, ClaimsPrincipal principal, AuthenticationProperties? properties) => Task.CompletedTask;

        public Task SignOutAsync(HttpContext context, string? scheme, AuthenticationProperties? properties)
        {
            SignedOut = scheme;
            return Task.CompletedTask;
        }
    }
}
