using Azure.Data.Tables;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Tests;

/// <summary>
/// What the authorization server relies on from its store, the same cases against memory and
/// Table Storage (T-0218): registered clients and what the clean-up knows of them, codes used
/// once, grants replaced and deleted only at the version read, and upload addresses taken once.
/// </summary>
internal abstract class OAuthStoreContract
{
    private const string Redirect = "http://127.0.0.1:33418/callback";
    private const string Resource = "http://localhost/mcp/editor";

    /// <summary>Makes an empty store.</summary>
    /// <param name="clock">The clock it takes registration times from.</param>
    /// <returns>The store.</returns>
    protected abstract Task<IOAuthStore> CreateAsync(TimeProvider clock);

    [Test]
    public async Task A_registered_client_reads_back_with_its_redirect_addresses_in_order()
    {
        var store = await CreateAsync(new TestClock());

        await store.SaveClientAsync(new OAuthClient("client1", "App", [Redirect, "https://app.example/cb"], FromDocument: false), CancellationToken.None);
        var client = await store.FindClientAsync("client1", CancellationToken.None);

        await Assert.That(client?.Name).IsEqualTo("App");
        await Assert.That(client!.RedirectUris).IsEquivalentTo([Redirect, "https://app.example/cb"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(client.FromDocument).IsFalse();
        await Assert.That(await store.FindClientAsync("client2", CancellationToken.None)).IsNull();
        await Assert.That(await store.FindClientAsync("https://app.example/client.json", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task The_clean_up_learns_when_a_client_registered_and_whether_it_has_a_grant()
    {
        // F-0060: what the clean-up needs to know.
        var clock = new TestClock();
        var store = await CreateAsync(clock);
        var registered = clock.GetUtcNow();
        await store.SaveClientAsync(new OAuthClient("client1", "App", [Redirect], FromDocument: false), CancellationToken.None);
        var fresh = (await store.ListClientsAsync(CancellationToken.None)).Single();

        await store.MarkClientIdleAsync("client1", registered.AddDays(2), CancellationToken.None);
        var idle = (await store.ListClientsAsync(CancellationToken.None)).Single();
        await store.MarkClientGrantedAsync("client1", CancellationToken.None);
        var granted = (await store.ListClientsAsync(CancellationToken.None)).Single();

        // A client described by its metadata document isn't stored: marking it changes nothing.
        await store.MarkClientGrantedAsync("https://app.example/client.json", CancellationToken.None);
        await store.MarkClientIdleAsync("nosuch", registered, CancellationToken.None);

        await Assert.That(fresh).IsEqualTo(new RegisteredClient("client1", registered, Granted: false, IdleSince: null));
        await Assert.That(idle).IsEqualTo(new RegisteredClient("client1", registered, Granted: false, IdleSince: registered.AddDays(2)));
        await Assert.That(granted).IsEqualTo(new RegisteredClient("client1", registered, Granted: true, IdleSince: null));
        await Assert.That((await store.ListClientsAsync(CancellationToken.None)).Select(c => c.Id)).IsEquivalentTo(["client1"]);
    }

    [Test]
    public async Task A_deleted_client_is_gone_and_deleting_it_again_is_no_error()
    {
        var store = await CreateAsync(new TestClock());
        await store.SaveClientAsync(new OAuthClient("client1", "App", [Redirect], FromDocument: false), CancellationToken.None);
        await store.SaveClientAsync(new OAuthClient("client2", "Other", [Redirect], FromDocument: false), CancellationToken.None);

        await store.DeleteClientAsync("client1", CancellationToken.None);
        await store.DeleteClientAsync("client1", CancellationToken.None);

        await Assert.That(await store.FindClientAsync("client1", CancellationToken.None)).IsNull();
        await Assert.That((await store.ListClientsAsync(CancellationToken.None)).Select(c => c.Id)).IsEquivalentTo(["client2"]);
    }

    [Test]
    public async Task A_code_reads_back_as_saved_and_its_hash_is_taken_once()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        var code = Code("abc123", now.AddMinutes(1)) with { Access = AppAccess.Publish, AskBeforePublishing = true };

        await store.SaveCodeAsync(code, CancellationToken.None);

        await Assert.That(await store.FindCodeAsync("abc123", CancellationToken.None)).IsEqualTo(code);
        await Assert.That(await store.FindCodeAsync("nosuch", CancellationToken.None)).IsNull();
        await Assert.That(async () => await store.SaveCodeAsync(code with { Email = "other@example.com" }, CancellationToken.None)).Throws<Exception>();
        await Assert.That((await store.FindCodeAsync("abc123", CancellationToken.None))?.Email).IsEqualTo("editor@example.com");
    }

    [Test]
    public async Task A_code_is_exchanged_once_and_a_second_exchange_learns_the_grant()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        var code = Code("abc123", now.AddMinutes(1));
        await store.SaveCodeAsync(code, CancellationToken.None);

        // Two exchanges at once: one gets the code unused, the other finds the winner's grant.
        var taken = await Task.WhenAll(
            store.UseCodeAsync("abc123", "grantA", now.AddDays(1), CancellationToken.None),
            store.UseCodeAsync("abc123", "grantB", now.AddDays(1), CancellationToken.None));
        var winner = taken.Single(c => c is { UsedBy: null });
        var grant = taken[0]!.UsedBy is null ? "grantA" : "grantB";
        var later = await store.UseCodeAsync("abc123", "grantC", now.AddDays(2), CancellationToken.None);
        var kept = await store.FindCodeAsync("abc123", CancellationToken.None);

        await Assert.That(winner).IsEqualTo(code);
        await Assert.That(taken.Single(c => c is { UsedBy: not null })!.UsedBy).IsEqualTo(grant);
        await Assert.That(later?.UsedBy).IsEqualTo(grant);

        // Kept as used until the time the exchange gave, not the code's own.
        await Assert.That(kept).IsEqualTo(code with { UsedBy = grant, ExpiresAt = now.AddDays(1) });
        await Assert.That(await store.UseCodeAsync("nosuch", "grantD", now.AddDays(1), CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_code_exchanged_again_before_its_grant_was_stored_is_marked_reused()
    {
        // T-0122: the first exchange then revokes the grant itself.
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.SaveCodeAsync(Code("abc123", now.AddMinutes(1)), CancellationToken.None);
        await store.UseCodeAsync("abc123", "grantA", now.AddDays(1), CancellationToken.None);

        await store.MarkCodeReusedAsync("abc123", CancellationToken.None);
        await store.MarkCodeReusedAsync("abc123", CancellationToken.None);
        await store.MarkCodeReusedAsync("nosuch", CancellationToken.None);

        var code = await store.FindCodeAsync("abc123", CancellationToken.None);
        await Assert.That(code?.Reused).IsTrue();
        await Assert.That(code?.UsedBy).IsEqualTo("grantA");
        await Assert.That(await store.FindCodeAsync("nosuch", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task The_clean_up_deletes_unused_codes_that_expired_and_used_ones_kept_long_enough()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.SaveCodeAsync(Code("expired1", now.AddMinutes(-1)), CancellationToken.None);
        await store.SaveCodeAsync(Code("expiring", now), CancellationToken.None);
        await store.SaveCodeAsync(Code("unused1", now.AddMinutes(1)), CancellationToken.None);
        await store.SaveCodeAsync(Code("used1", now.AddMinutes(-1)), CancellationToken.None);
        await store.UseCodeAsync("used1", "grantA", now.AddDays(1), CancellationToken.None);

        var first = await store.DeleteExpiredCodesAsync(now, CancellationToken.None);
        var afterFirst = await FindCodesAsync(store, "expired1", "expiring", "unused1", "used1");
        var second = await store.DeleteExpiredCodesAsync(now.AddDays(2), CancellationToken.None);

        await Assert.That(first).IsEqualTo(2);
        await Assert.That(afterFirst).IsEquivalentTo(["unused1", "used1"]);
        await Assert.That(second).IsEqualTo(2);
        await Assert.That(await FindCodesAsync(store, "unused1", "used1")).IsEmpty();
    }

    [Test]
    public async Task A_grant_reads_back_as_added_with_a_version()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        var plain = Grant("grant1", now);
        var full = Grant("grant2", now) with
        {
            PreviousRefreshHash = "h0",
            Access = AppAccess.Publish,
            RetiredRefreshHashes = "hx hy",
            Retried = true,
            AskBeforePublishing = true,
        };

        await store.AddGrantAsync(plain, CancellationToken.None);
        await store.AddGrantAsync(full, CancellationToken.None);
        var one = await store.FindGrantAsync("grant1", CancellationToken.None);
        var two = await store.FindGrantAsync("grant2", CancellationToken.None);

        await Assert.That(one?.Version).IsNotNull().And.IsNotEmpty();
        await Assert.That(one! with { Version = null }).IsEqualTo(plain);
        await Assert.That(two! with { Version = null }).IsEqualTo(full);
        await Assert.That(await store.FindGrantAsync("nosuch", CancellationToken.None)).IsNull();
        await Assert.That(await store.FindGrantAsync("bad/key", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_grant_with_an_ID_in_use_is_refused()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.AddGrantAsync(Grant("grant1", now), CancellationToken.None);

        await Assert.That(async () => await store.AddGrantAsync(Grant("grant1", now) with { Email = "other@example.com" }, CancellationToken.None)).Throws<Exception>();
        await Assert.That((await store.FindGrantAsync("grant1", CancellationToken.None))?.Email).IsEqualTo("editor@example.com");
    }

    [Test]
    public async Task A_grant_is_replaced_only_at_the_version_read()
    {
        // A refresh replaces it; of two at once, only the first does.
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.AddGrantAsync(Grant("grant1", now), CancellationToken.None);
        var read = (await store.FindGrantAsync("grant1", CancellationToken.None))!;

        var replaced = await store.ReplaceGrantAsync(read with { RefreshHash = "h2", PreviousRefreshHash = "h1", UsedAt = now.AddHours(1) }, CancellationToken.None);
        var stale = await store.ReplaceGrantAsync(read with { RefreshHash = "h3" }, CancellationToken.None);
        var missing = await store.ReplaceGrantAsync(Grant("nosuch", now) with { Version = read.Version }, CancellationToken.None);
        var kept = await store.FindGrantAsync("grant1", CancellationToken.None);

        await Assert.That(replaced).IsTrue();
        await Assert.That(stale).IsFalse();
        await Assert.That(missing).IsFalse();
        await Assert.That(kept?.RefreshHash).IsEqualTo("h2");
        await Assert.That(kept?.PreviousRefreshHash).IsEqualTo("h1");
        await Assert.That(kept?.UsedAt).IsEqualTo(now.AddHours(1));
        await Assert.That(kept?.Version).IsNotEqualTo(read.Version);
        await Assert.That(await store.ReplaceGrantAsync(kept! with { RefreshHash = "h4" }, CancellationToken.None)).IsTrue();
    }

    [Test]
    public async Task A_grant_is_deleted_at_its_version_or_whatever_it_is()
    {
        // At a version: one refreshed since isn't deleted (F-0115, the clean-up).
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.AddGrantAsync(Grant("grant1", now), CancellationToken.None);
        await store.AddGrantAsync(Grant("grant2", now), CancellationToken.None);
        var read = (await store.FindGrantAsync("grant1", CancellationToken.None))!;
        await store.ReplaceGrantAsync(read with { RefreshHash = "h2" }, CancellationToken.None);
        var current = (await store.FindGrantAsync("grant2", CancellationToken.None))!;

        var stale = await store.DeleteGrantAsync("grant1", CancellationToken.None, read.Version);
        var any = await store.DeleteGrantAsync("grant1", CancellationToken.None);
        var again = await store.DeleteGrantAsync("grant1", CancellationToken.None);
        var atVersion = await store.DeleteGrantAsync("grant2", CancellationToken.None, current.Version);

        await Assert.That((stale, any, again, atVersion)).IsEqualTo((false, true, false, true));
        await Assert.That(await store.ListGrantsAsync(null, CancellationToken.None)).IsEmpty();
        await Assert.That(await store.DeleteGrantAsync("bad/key", CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task Grants_list_by_editor_whatever_the_case_or_everyones()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        await store.AddGrantAsync(Grant("grant1", now), CancellationToken.None);
        await store.AddGrantAsync(Grant("grant2", now) with { Email = "Editor@Example.com" }, CancellationToken.None);
        await store.AddGrantAsync(Grant("grant3", now) with { Email = "other@example.com" }, CancellationToken.None);

        await Assert.That((await store.ListGrantsAsync(" EDITOR@example.com", CancellationToken.None)).Select(g => g.Id)).IsEquivalentTo(["grant1", "grant2"]);
        await Assert.That((await store.ListGrantsAsync(null, CancellationToken.None)).Select(g => g.Id)).IsEquivalentTo(["grant1", "grant2", "grant3"]);
        await Assert.That(await store.ListGrantsAsync("nobody@example.com", CancellationToken.None)).IsEmpty();
        await Assert.That((await store.ListGrantsAsync(null, CancellationToken.None)).All(g => !string.IsNullOrEmpty(g.Version))).IsTrue();
    }

    [Test]
    public async Task An_upload_address_is_taken_once_expired_or_not()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        var ticket = new MediaUploadTicket("up1", "grant1", "editor@example.com", "App", "photo.jpg", "A photo", now.AddMinutes(5), "old.jpg", ReplaceConfirmed: true);
        var plain = new MediaUploadTicket("up2", "grant1", "editor@example.com", "App", "notes.pdf", null, now.AddMinutes(-5));
        await store.SaveUploadAsync(ticket, CancellationToken.None);
        await store.SaveUploadAsync(plain, CancellationToken.None);

        var taken = await Task.WhenAll(store.TakeUploadAsync("up1", CancellationToken.None), store.TakeUploadAsync("up1", CancellationToken.None));
        var expired = await store.TakeUploadAsync("up2", CancellationToken.None);

        await Assert.That(taken.OfType<MediaUploadTicket>()).IsEquivalentTo([ticket]);
        await Assert.That(expired).IsEqualTo(plain);
        await Assert.That(await store.TakeUploadAsync("up1", CancellationToken.None)).IsNull();
        await Assert.That(await store.TakeUploadAsync("nosuch", CancellationToken.None)).IsNull();
        await Assert.That(await store.TakeUploadAsync("bad/key", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task Upload_addresses_count_per_grant_until_they_expire_and_then_go()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        foreach (var (hash, grant, expires) in new[] { ("up1", "grant1", now.AddMinutes(5)), ("up2", "grant1", now.AddMinutes(10)), ("up3", "grant1", now), ("up4", "grant2", now.AddMinutes(5)) })
        {
            await store.SaveUploadAsync(new MediaUploadTicket(hash, grant, "editor@example.com", "App", $"{hash}.jpg", null, expires), CancellationToken.None);
        }

        var counted = await store.CountUploadsAsync("grant1", now, CancellationToken.None);
        var later = await store.CountUploadsAsync("grant1", now.AddMinutes(6), CancellationToken.None);
        var deleted = await store.DeleteExpiredUploadsAsync(now.AddMinutes(6), CancellationToken.None);

        await Assert.That(counted).IsEqualTo(2);
        await Assert.That(later).IsEqualTo(1);
        await Assert.That(deleted).IsEqualTo(3);
        await Assert.That(await store.CountUploadsAsync("grant1", now, CancellationToken.None)).IsEqualTo(1);
        await Assert.That(await store.TakeUploadAsync("up1", CancellationToken.None)).IsNull();
        await Assert.That((await store.TakeUploadAsync("up2", CancellationToken.None))?.FileName).IsEqualTo("up2.jpg");
        await Assert.That(await store.DeleteExpiredUploadsAsync(now.AddMinutes(6), CancellationToken.None)).IsEqualTo(0);
    }

    [Test]
    public async Task An_upload_address_with_a_hash_in_use_is_refused()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(new TestClock());
        var ticket = new MediaUploadTicket("up1", "grant1", "editor@example.com", "App", "photo.jpg", null, now.AddMinutes(5));
        await store.SaveUploadAsync(ticket, CancellationToken.None);

        await Assert.That(async () => await store.SaveUploadAsync(ticket with { FileName = "other.jpg" }, CancellationToken.None)).Throws<Exception>();
        await Assert.That(await store.TakeUploadAsync("up1", CancellationToken.None)).IsEqualTo(ticket);
    }

    private static AuthorizationCode Code(string hash, DateTimeOffset expires) =>
        new(hash, "client1", "App", Redirect, "challenge", "editor@example.com", Resource, expires);

    private static OAuthGrant Grant(string id, DateTimeOffset now) =>
        new(id, "editor@example.com", "client1", "App", Resource, now, now, "h1", null, now.AddDays(30));

    private static async Task<List<string>> FindCodesAsync(IOAuthStore store, params string[] hashes)
    {
        var found = new List<string>();
        foreach (var hash in hashes)
        {
            if (await store.FindCodeAsync(hash, CancellationToken.None) is not null)
            {
                found.Add(hash);
            }
        }

        return found;
    }
}

/// <summary>The OAuth store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryOAuthStoreTests : OAuthStoreContract
{
    /// <inheritdoc />
    protected override Task<IOAuthStore> CreateAsync(TimeProvider clock) => Task.FromResult<IOAuthStore>(new MemoryOAuthStore(clock));
}

/// <summary>The OAuth store's cases against Table Storage (Azurite), and the rows it reads from older versions of the app.</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableOAuthStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableOAuthStoreTests(ContractStorage storage) : OAuthStoreContract
{
    /// <inheritdoc />
    protected override async Task<IOAuthStore> CreateAsync(TimeProvider clock)
    {
        await storage.EmptyAsync();
        return new TableOAuthStore(storage.Tables, clock);
    }

    [Test]
    public async Task Grants_from_before_the_access_levels_keep_publishing()
    {
        // F-0070: older grants have only CanPublish; anything unknown is the least access.
        var store = await CreateAsync(TimeProvider.System);
        await store.FindGrantAsync("none", CancellationToken.None); // Creates the tables.
        var grants = storage.Tables.GetTableClient("oauthgrants");
        await grants.UpsertEntityAsync(new TableEntity("grant", "old1") { ["Email"] = "editor@example.com", ["ClientId"] = "client1", ["CanPublish"] = true });
        await grants.UpsertEntityAsync(new TableEntity("grant", "old2") { ["Email"] = "editor@example.com", ["ClientId"] = "client1", ["CanPublish"] = false });
        await grants.UpsertEntityAsync(new TableEntity("grant", "odd1") { ["Email"] = "editor@example.com", ["ClientId"] = "client1", ["Access"] = "Everything" });

        await Assert.That((await store.FindGrantAsync("old1", CancellationToken.None))?.Access).IsEqualTo(AppAccess.Publish);
        await Assert.That((await store.FindGrantAsync("old2", CancellationToken.None))?.Access).IsEqualTo(AppAccess.Drafts);
        await Assert.That((await store.FindGrantAsync("odd1", CancellationToken.None))?.Access).IsEqualTo(AppAccess.Drafts);
    }

    [Test]
    public async Task A_grant_keeps_saying_whether_it_publishes_for_an_older_app_after_a_rollback()
    {
        var now = DateTimeOffset.UtcNow;
        var store = await CreateAsync(TimeProvider.System);
        await store.AddGrantAsync(new OAuthGrant("grant1", "editor@example.com", "client1", "App", "r", now, now, "h1", null, now.AddDays(30), AppAccess.Publish), CancellationToken.None);
        await store.AddGrantAsync(new OAuthGrant("grant2", "editor@example.com", "client1", "App", "r", now, now, "h1", null, now.AddDays(30), AppAccess.Edit), CancellationToken.None);
        var grants = storage.Tables.GetTableClient("oauthgrants");

        await Assert.That((await grants.GetEntityAsync<TableEntity>("grant", "grant1")).Value.GetBoolean("CanPublish")).IsTrue();
        await Assert.That((await grants.GetEntityAsync<TableEntity>("grant", "grant2")).Value.GetBoolean("CanPublish")).IsFalse();
    }
}
