namespace Weesite.Search.Tests;

/// <summary>
/// What the search index provider and the re-index job rely on from the vector store, the same
/// cases against memory and Blob Storage (T-0218): an item's vectors read back as saved, a save
/// replaces them, models are kept apart, deletes and the list, two writers at once, and keys that
/// aren't items refused.
/// </summary>
internal abstract class VectorStoreContract
{
    private const string Model = "model-a";

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IVectorStore> CreateAsync();

    /// <summary>Another replica's store on the same storage: the same store in memory.</summary>
    /// <param name="store">The store.</param>
    /// <returns>The other replica's.</returns>
    protected abstract IVectorStore Replica(IVectorStore store);

    [Test]
    public async Task An_empty_store_has_nothing_and_a_delete_is_no_error()
    {
        var store = await CreateAsync();

        await store.DeleteAsync(Model, "post/none", CancellationToken.None);

        await Assert.That(await store.LoadAsync(Model, CancellationToken.None)).IsEmpty();
        await Assert.That(await store.ListAsync(Model, CancellationToken.None)).IsEmpty();
    }

    [Test]
    public async Task Items_vectors_read_back_as_saved()
    {
        var store = await CreateAsync();
        float[] one = [0.6f, 0.8f, 0f], two = [1f, 0f, float.Epsilon], three = [-0.5f, 0.5f, 0.70710677f];

        await store.SaveAsync(Model, "post/first", Vectors(("h1", one), ("h2", two)), CancellationToken.None);
        await store.SaveAsync(Model, "page/about", Vectors(("h3", three)), CancellationToken.None);
        await store.SaveAsync(Model, "special/not-found", Vectors(), CancellationToken.None);

        var loaded = await Replica(store).LoadAsync(Model, CancellationToken.None);

        await Assert.That(loaded.Keys).IsEquivalentTo(["post/first", "page/about", "special/not-found"]);
        await Assert.That(loaded["post/first"].Keys).IsEquivalentTo(["h1", "h2"]);
        await Assert.That(loaded["post/first"]["h1"]).IsEquivalentTo(one, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(loaded["post/first"]["h2"]).IsEquivalentTo(two, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(loaded["page/about"]["h3"]).IsEquivalentTo(three, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(loaded["special/not-found"]).IsEmpty();
    }

    [Test]
    public async Task A_save_replaces_the_items_vectors_also_for_a_store_that_loaded_them()
    {
        var store = await CreateAsync();
        var other = Replica(store);
        await store.SaveAsync(Model, "post/first", Vectors(("h1", [1f, 0f]), ("h2", [0f, 1f])), CancellationToken.None);
        var before = await other.LoadAsync(Model, CancellationToken.None);

        await store.SaveAsync(Model, "post/first", Vectors(("h3", [0.6f, 0.8f])), CancellationToken.None);
        var after = await other.LoadAsync(Model, CancellationToken.None);

        await Assert.That(before["post/first"].Keys).IsEquivalentTo(["h1", "h2"]);
        await Assert.That(after["post/first"].Keys).IsEquivalentTo(["h3"]);
        await Assert.That(after["post/first"]["h3"]).IsEquivalentTo([0.6f, 0.8f], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task Models_are_kept_apart()
    {
        var store = await CreateAsync();
        await store.SaveAsync(Model, "post/first", Vectors(("h1", [1f, 0f])), CancellationToken.None);
        await store.SaveAsync("model-b", "post/first", Vectors(("h1", [0f, 0f, 1f])), CancellationToken.None);
        await store.SaveAsync("model-b", "post/second", Vectors(("h2", [0f, 1f, 0f])), CancellationToken.None);

        await store.DeleteAsync(Model, "post/first", CancellationToken.None);

        await Assert.That(await store.LoadAsync(Model, CancellationToken.None)).IsEmpty();
        await Assert.That(await store.ListAsync("model-b", CancellationToken.None)).IsEquivalentTo(["post/first", "post/second"]);
        await Assert.That((await store.LoadAsync("model-b", CancellationToken.None))["post/first"]["h1"]).IsEquivalentTo([0f, 0f, 1f], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await store.LoadAsync("model-c", CancellationToken.None)).IsEmpty();
    }

    [Test]
    public async Task A_delete_removes_the_item_from_the_load_and_the_list()
    {
        // As the re-index job does: save every item, then delete those the list has that it didn't save.
        var store = await CreateAsync();
        foreach (var item in new[] { "post/first", "post/second", "page/about" })
        {
            await store.SaveAsync(Model, item, Vectors(("h", [1f])), CancellationToken.None);
        }

        await store.DeleteAsync(Model, "post/second", CancellationToken.None);
        await Replica(store).DeleteAsync(Model, "post/second", CancellationToken.None);

        await Assert.That(await store.ListAsync(Model, CancellationToken.None)).IsEquivalentTo(["post/first", "page/about"]);
        await Assert.That((await store.LoadAsync(Model, CancellationToken.None)).Keys).IsEquivalentTo(["post/first", "page/about"]);
    }

    [Test]
    public async Task Two_writers_at_once_store_every_item_and_one_whole_save_of_the_same()
    {
        var store = await CreateAsync();
        var other = Replica(store);

        await Task.WhenAll(Enumerable.Range(0, 10).Select(i => (i % 2 == 0 ? store : other).SaveAsync(Model, $"post/p{i}", Vectors(($"h{i}", [i])), CancellationToken.None)));
        await Task.WhenAll(
            store.SaveAsync(Model, "post/same", Vectors(("a1", [1f]), ("a2", [2f])), CancellationToken.None),
            other.SaveAsync(Model, "post/same", Vectors(("b1", [3f]), ("b2", [4f])), CancellationToken.None));

        var loaded = await store.LoadAsync(Model, CancellationToken.None);

        await Assert.That(loaded.Count).IsEqualTo(11);
        await Assert.That(loaded["post/p7"]["h7"]).IsEquivalentTo([7f], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(string.Join(",", loaded["post/same"].Keys.Order(StringComparer.Ordinal))).IsIn(["a1,a2", "b1,b2"]);
    }

    [Test]
    [Arguments("../evil")]
    [Arguments("post/")]
    [Arguments("post/../x")]
    [Arguments("media/a")]
    [Arguments("post/Not-A-Slug")]
    public async Task A_key_that_isnt_an_item_is_refused(string key)
    {
        var store = await CreateAsync();

        await Assert.That(async () => await store.SaveAsync(Model, key, Vectors(("h", [1f])), CancellationToken.None)).Throws<ArgumentException>();
        await store.DeleteAsync(Model, key, CancellationToken.None);

        await Assert.That(await store.ListAsync(Model, CancellationToken.None)).IsEmpty();
        await Assert.That(await store.LoadAsync(Model, CancellationToken.None)).IsEmpty();
    }

    private static Dictionary<string, float[]> Vectors(params (string Hash, float[] Vector)[] vectors) =>
        vectors.ToDictionary(v => v.Hash, v => v.Vector, StringComparer.Ordinal);
}

/// <summary>The vector store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryVectorStoreTests : VectorStoreContract
{
    /// <inheritdoc />
    protected override Task<IVectorStore> CreateAsync() => Task.FromResult<IVectorStore>(new MemoryVectorStore());

    /// <inheritdoc />
    protected override IVectorStore Replica(IVectorStore store) => store;
}

/// <summary>The vector store's cases against Blob Storage (Azurite), and the files only it reads.</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(BlobVectorStoreTests))]
[ClassDataSource<ContractBlobs>(Shared = SharedType.PerClass)]
internal sealed class BlobVectorStoreTests(ContractBlobs storage) : VectorStoreContract
{
    /// <inheritdoc />
    protected override async Task<IVectorStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new BlobVectorStore(storage.Blobs);
    }

    /// <inheritdoc />
    protected override IVectorStore Replica(IVectorStore store) => new BlobVectorStore(storage.Blobs);

    [Test]
    public async Task Vectors_are_a_file_per_model_and_item()
    {
        var store = await CreateAsync();

        await store.SaveAsync("model-a", "post/first", new Dictionary<string, float[]> { ["h1"] = [1f, 0f] }, CancellationToken.None);

        await Assert.That((await storage.Blobs.GetBlobContainerClient(BlobVectorStore.ContainerName).GetBlobClient("model-a/post/first.json").ExistsAsync()).Value).IsTrue();
    }

    [Test]
    public async Task A_load_skips_unreadable_files_and_reads_again_only_what_changed()
    {
        // F-0111: one bad file dropped every stored vector, and every reload downloaded them all.
        var store = await CreateAsync();
        await store.SaveAsync("model-a", "post/first", new Dictionary<string, float[]> { ["h1"] = [1f, 0f] }, CancellationToken.None);
        await store.SaveAsync("model-a", "post/second", new Dictionary<string, float[]> { ["h2"] = [0f, 1f] }, CancellationToken.None);
        var container = storage.Blobs.GetBlobContainerClient(BlobVectorStore.ContainerName);
        await container.GetBlobClient("model-a/post/broken.json").UploadAsync(BinaryData.FromString("{not json"));
        await container.GetBlobClient("model-a/post/empty.json").UploadAsync(BinaryData.FromString("""{"model":"model-a","dimensions":2}"""));
        await container.GetBlobClient("model-a/post/base64.json").UploadAsync(BinaryData.FromString("""{"model":"model-a","dimensions":2,"chunks":{"h":"%%"}}"""));

        var first = await store.LoadAsync("model-a", CancellationToken.None);
        await store.SaveAsync("model-a", "post/second", new Dictionary<string, float[]> { ["h3"] = [0.6f, 0.8f] }, CancellationToken.None);
        await store.DeleteAsync("model-a", "post/first", CancellationToken.None);
        var second = await store.LoadAsync("model-a", CancellationToken.None);

        await Assert.That(first["post/first"]["h1"]).IsEquivalentTo([1f, 0f]);
        await Assert.That(first["post/second"].Keys).IsEquivalentTo(["h2"]);
        await Assert.That(first.ContainsKey("post/broken")).IsFalse();
        await Assert.That(first.ContainsKey("post/base64")).IsFalse();
        await Assert.That(first["post/empty"]).IsEmpty();
        await Assert.That(second.ContainsKey("post/first")).IsFalse();
        await Assert.That(second["post/second"].Keys).IsEquivalentTo(["h3"]);
    }
}
