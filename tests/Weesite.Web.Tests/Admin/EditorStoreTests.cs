using Weesite.Web.Admin;

namespace Weesite.Web.Tests;

/// <summary>
/// What the allowlist relies on from its store, the same cases against memory and Table Storage
/// (T-0218): editors by address in any case, the list in address order, removals, and when an
/// address last ended its sessions.
/// </summary>
internal abstract class EditorStoreContract
{
    private static readonly DateTimeOffset At = new(2026, 11, 29, 9, 30, 0, TimeSpan.Zero);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IEditorStore> CreateAsync();

    [Test]
    public async Task An_editor_is_found_by_their_address_in_any_case()
    {
        var store = await CreateAsync();
        var editor = new Editor("Writer#1@Example.com", EditorRole.Author, "boss@example.com", At);

        await store.SetAsync(editor, CancellationToken.None);

        await Assert.That(await store.FindAsync("writer#1@example.com", CancellationToken.None)).IsEqualTo(editor);
        await Assert.That(await store.FindAsync(" WRITER#1@EXAMPLE.COM ", CancellationToken.None)).IsEqualTo(editor);
        await Assert.That(await store.FindAsync("other@example.com", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task An_address_is_kept_without_the_spaces_around_it()
    {
        var store = await CreateAsync();

        await store.SetAsync(new Editor("  writer@example.com ", EditorRole.Author, "boss@example.com", At), CancellationToken.None);

        await Assert.That((await store.FindAsync("writer@example.com", CancellationToken.None))?.Email).IsEqualTo("writer@example.com");
        await Assert.That((await store.ListAsync(CancellationToken.None)).Single().Email).IsEqualTo("writer@example.com");
    }

    [Test]
    public async Task Setting_an_editor_again_changes_them_rather_than_adding_another()
    {
        var store = await CreateAsync();
        await store.SetAsync(new Editor("writer@example.com", EditorRole.Author, "boss@example.com", At), CancellationToken.None);

        var changed = new Editor("Writer@example.com", EditorRole.Admin, "other@example.com", At.AddHours(1));
        await store.SetAsync(changed, CancellationToken.None);

        await Assert.That(await store.ListAsync(CancellationToken.None)).IsEquivalentTo([changed]);
    }

    [Test]
    public async Task The_list_is_in_address_order_whatever_the_case()
    {
        var store = await CreateAsync();
        foreach (var email in new[] { "carol@example.com", "Alice@example.com", "bob@example.com" })
        {
            await store.SetAsync(new Editor(email, EditorRole.Author, "boss@example.com", At), CancellationToken.None);
        }

        await Assert.That((await store.ListAsync(CancellationToken.None)).Select(e => e.Email))
            .IsEquivalentTo(["Alice@example.com", "bob@example.com", "carol@example.com"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task A_removal_says_whether_the_editor_was_there()
    {
        var store = await CreateAsync();
        await store.SetAsync(new Editor("writer@example.com", EditorRole.Author, "boss@example.com", At), CancellationToken.None);
        await store.SetAsync(new Editor("other@example.com", EditorRole.Author, "boss@example.com", At), CancellationToken.None);

        var removed = await store.RemoveAsync("WRITER@example.com", CancellationToken.None);
        var again = await store.RemoveAsync("writer@example.com", CancellationToken.None);

        await Assert.That(removed).IsTrue();
        await Assert.That(again).IsFalse();
        await Assert.That(await store.RemoveAsync("nobody@example.com", CancellationToken.None)).IsFalse();
        await Assert.That(await store.FindAsync("writer@example.com", CancellationToken.None)).IsNull();
        await Assert.That((await store.ListAsync(CancellationToken.None)).Select(e => e.Email)).IsEquivalentTo(["other@example.com"]);
    }

    [Test]
    public async Task Ended_sessions_are_kept_by_address_beside_the_editors_without_being_listed()
    {
        var store = await CreateAsync();
        await store.SetAsync(new Editor("writer@example.com", EditorRole.Author, "boss@example.com", At), CancellationToken.None);

        var before = await store.FindSessionsEndedAsync("writer@example.com", CancellationToken.None);
        await store.EndSessionsAsync("Writer@example.com", At.AddHours(1), CancellationToken.None);
        var first = await store.FindSessionsEndedAsync("WRITER@example.com", CancellationToken.None);
        await store.EndSessionsAsync("writer@example.com", At.AddHours(2), CancellationToken.None);

        // A configured admin isn't an editor in the store, and can end their sessions too; a
        // removed editor's ended sessions stay ended.
        await store.EndSessionsAsync("boss@example.com", At.AddHours(3), CancellationToken.None);
        await store.RemoveAsync("writer@example.com", CancellationToken.None);

        await Assert.That(before).IsNull();
        await Assert.That(first).IsEqualTo(At.AddHours(1));
        await Assert.That(await store.FindSessionsEndedAsync("writer@example.com", CancellationToken.None)).IsEqualTo(At.AddHours(2));
        await Assert.That(await store.FindSessionsEndedAsync("boss@example.com", CancellationToken.None)).IsEqualTo(At.AddHours(3));
        await Assert.That(await store.FindSessionsEndedAsync("nobody@example.com", CancellationToken.None)).IsNull();
        await Assert.That(await store.ListAsync(CancellationToken.None)).IsEmpty();
    }
}

/// <summary>The editor store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryEditorStoreTests : EditorStoreContract
{
    /// <inheritdoc />
    protected override Task<IEditorStore> CreateAsync() => Task.FromResult<IEditorStore>(new MemoryEditorStore());
}

/// <summary>The editor store's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableEditorStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableEditorStoreTests(ContractStorage storage) : EditorStoreContract
{
    /// <inheritdoc />
    protected override async Task<IEditorStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableEditorStore(storage.Tables);
    }
}
