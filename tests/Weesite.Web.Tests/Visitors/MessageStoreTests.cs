using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// What the messages page, the digest and the clean-up rely on from the message store, the same
/// cases against memory and Table Storage (T-0218): a message reads back as sent, pages newest
/// first across months with the counts, read and delete, a received range for the digest, and the
/// 12 months' clean-up.
/// </summary>
internal abstract class MessageStoreContract
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Makes an empty store.</summary>
    /// <returns>The store.</returns>
    protected abstract Task<IMessageStore> CreateAsync();

    [Test]
    public async Task A_message_reads_back_as_sent()
    {
        var store = await CreateAsync();
        var message = new ContactMessage(ContactMessage.NewId(Now), "Ada", "ada@example.org", "Hello,\nthere.", Now, Read: false, Unverified: true);

        await store.AddAsync(message, CancellationToken.None);

        await Assert.That(await store.GetAsync(message.Id, CancellationToken.None)).IsEqualTo(message);
        await Assert.That(await store.GetAsync(ContactMessage.NewId(Now), CancellationToken.None)).IsNull();
        await Assert.That(await store.GetAsync("not-an-id", CancellationToken.None)).IsNull();
    }

    [Test]
    public async Task A_message_with_an_ID_in_use_is_refused()
    {
        var store = await CreateAsync();
        var message = Message(Now, "Ada");
        await store.AddAsync(message, CancellationToken.None);

        await Assert.That(async () => await store.AddAsync(message with { Name = "Bob" }, CancellationToken.None)).Throws<Exception>();
        await Assert.That((await store.GetAsync(message.Id, CancellationToken.None))?.Name).IsEqualTo("Ada");
    }

    [Test]
    public async Task Pages_go_newest_first_across_months_with_the_counts()
    {
        var store = await CreateAsync();
        var times = new[] { Now.AddMonths(-2), Now, Now.AddDays(-40), Now.AddMinutes(-1), Now.AddMonths(-1) };
        foreach (var (at, i) in times.Select((at, i) => (at, i)))
        {
            await store.AddAsync(Message(at, $"M{i}", read: i % 2 == 0), CancellationToken.None);
        }

        // Each page spans two months' partitions.
        var first = await store.ListAsync(0, 3, CancellationToken.None);
        var second = await store.ListAsync(3, 3, CancellationToken.None);
        var past = await store.ListAsync(10, 2, CancellationToken.None);

        await Assert.That(first.Messages.Select(m => m.Name)).IsEquivalentTo(["M1", "M3", "M4"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(second.Messages.Select(m => m.Name)).IsEquivalentTo(["M2", "M0"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That((second.Messages[0].Received, second.Messages[0].Read)).IsEqualTo((times[2], true));
        await Assert.That(past.Messages).IsEmpty();
        await Assert.That((first.Total, first.Unread)).IsEqualTo((5, 2));
        await Assert.That((past.Total, past.Unread)).IsEqualTo((5, 2));
        await Assert.That(await store.CountUnreadAsync(CancellationToken.None)).IsEqualTo(2);
    }

    [Test]
    public async Task A_message_is_marked_read_once()
    {
        var store = await CreateAsync();
        var message = Message(Now, "Ada");
        await store.AddAsync(message, CancellationToken.None);
        var before = await store.CountUnreadAsync(CancellationToken.None);

        var first = await store.MarkReadAsync(message.Id, CancellationToken.None);
        var again = await store.MarkReadAsync(message.Id, CancellationToken.None);

        await Assert.That((first, again)).IsEqualTo((true, false));
        await Assert.That((await store.GetAsync(message.Id, CancellationToken.None))?.Read).IsTrue();
        await Assert.That(before).IsEqualTo(1);
        await Assert.That(await store.CountUnreadAsync(CancellationToken.None)).IsEqualTo(0);
        await Assert.That(await store.MarkReadAsync(ContactMessage.NewId(Now), CancellationToken.None)).IsFalse();
        await Assert.That(await store.MarkReadAsync("not-an-id", CancellationToken.None)).IsFalse();
    }

    [Test]
    public async Task A_delete_says_whether_the_message_was_there()
    {
        var store = await CreateAsync();
        var message = Message(Now, "Ada");
        await store.AddAsync(message, CancellationToken.None);
        await store.AddAsync(Message(Now.AddMinutes(-1), "Bob"), CancellationToken.None);

        var deleted = await store.DeleteAsync(message.Id, CancellationToken.None);
        var again = await store.DeleteAsync(message.Id, CancellationToken.None);

        await Assert.That((deleted, again)).IsEqualTo((true, false));
        await Assert.That(await store.DeleteAsync("not-an-id", CancellationToken.None)).IsFalse();
        await Assert.That((await store.ListAsync(0, 10, CancellationToken.None)).Messages.Select(m => m.Name)).IsEquivalentTo(["Bob"]);
        await Assert.That(await store.CountUnreadAsync(CancellationToken.None)).IsEqualTo(1);
    }

    [Test]
    public async Task Deleting_the_read_ones_leaves_the_unread()
    {
        var store = await CreateAsync();
        await store.AddAsync(Message(Now, "Unread"), CancellationToken.None);
        await store.AddAsync(Message(Now.AddMinutes(-1), "Read", read: true), CancellationToken.None);
        await store.AddAsync(Message(Now.AddMonths(-1), "Old read", read: true), CancellationToken.None);

        var deleted = await store.DeleteReadAsync(CancellationToken.None);

        await Assert.That(deleted).IsEqualTo(2);
        await Assert.That((await store.ListAsync(0, 10, CancellationToken.None)).Messages.Select(m => m.Name)).IsEquivalentTo(["Unread"]);
        await Assert.That(await store.DeleteReadAsync(CancellationToken.None)).IsEqualTo(0);
    }

    [Test]
    public async Task The_digest_reads_a_range_without_its_start_and_with_its_end_oldest_first()
    {
        // F-0250: across a month's end, to the tick.
        var store = await CreateAsync();
        var after = new DateTimeOffset(2026, 10, 31, 23, 30, 0, TimeSpan.Zero);
        var until = after.AddHours(1);
        var times = new[] { until, after.AddTicks(-1), after.AddMinutes(45), after, until.AddTicks(1), after.AddTicks(1) };
        foreach (var (at, i) in times.Select((at, i) => (at, i)))
        {
            await store.AddAsync(Message(at, $"M{i}"), CancellationToken.None);
        }

        var received = await store.ReceivedAsync(after, until, CancellationToken.None);

        await Assert.That(received.Select(m => m.Name)).IsEquivalentTo(["M5", "M2", "M0"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(await store.ReceivedAsync(until, until.AddHours(1), CancellationToken.None)).HasSingleItem();
    }

    [Test]
    public async Task The_clean_up_deletes_what_arrived_before_a_moment()
    {
        var store = await CreateAsync();
        var cutOff = Now.AddMonths(-12);
        await store.AddAsync(Message(cutOff.AddDays(-40), "Older"), CancellationToken.None);
        await store.AddAsync(Message(cutOff.AddTicks(-1), "Old", read: true), CancellationToken.None);
        await store.AddAsync(Message(cutOff, "Kept"), CancellationToken.None);
        await store.AddAsync(Message(Now, "New"), CancellationToken.None);

        var deleted = await store.DeleteOlderThanAsync(cutOff, CancellationToken.None);

        await Assert.That(deleted).IsEqualTo(2);
        await Assert.That((await store.ListAsync(0, 10, CancellationToken.None)).Messages.Select(m => m.Name)).IsEquivalentTo(["New", "Kept"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private static ContactMessage Message(DateTimeOffset at, string name, bool read = false) =>
        new(ContactMessage.NewId(at), name, "someone@example.org", "Text.", at, read, Unverified: false);
}

/// <summary>The message store's cases against memory.</summary>
[InheritsTests]
internal sealed class MemoryMessageStoreTests : MessageStoreContract
{
    /// <inheritdoc />
    protected override Task<IMessageStore> CreateAsync() => Task.FromResult<IMessageStore>(new MemoryMessageStore());
}

/// <summary>The message store's cases against Table Storage (Azurite).</summary>
/// <param name="storage">Azurite, emptied before each test.</param>
[InheritsTests]
[Category("containers")]
[NotInParallel(nameof(TableMessageStoreTests))]
[ClassDataSource<ContractStorage>(Shared = SharedType.PerClass)]
internal sealed class TableMessageStoreTests(ContractStorage storage) : MessageStoreContract
{
    /// <inheritdoc />
    protected override async Task<IMessageStore> CreateAsync()
    {
        await storage.EmptyAsync();
        return new TableMessageStore(storage.Tables);
    }
}
