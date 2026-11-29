using Weesite.Content.Markdown;

namespace Weesite.Content.Tests;

/// <summary>
/// The renderer's and exporter's cache (T-0177, T-0218): results up to a size in all, in two
/// generations; when the newer is over half the size the older goes, and a result used again moves
/// to the newer, so what's used often stays.
/// </summary>
internal sealed class BoundedCacheTests
{
    [Test]
    public async Task A_result_is_found_until_it_is_replaced_or_removed()
    {
        var cache = new BoundedCache<string, string>(100, v => v.Length);

        cache.Add("a", "one");
        var first = cache.TryGet("a", out var one) ? one : null;
        cache.Add("a", "two");
        var second = cache.TryGet("a", out var two) ? two : null;
        cache.Remove("a");
        cache.Remove("never");

        await Assert.That((first, second)).IsEqualTo(("one", "two"));
        await Assert.That(cache.TryGet("a", out _)).IsFalse();
        await Assert.That(cache.TryGet("never", out _)).IsFalse();
    }

    [Test]
    public async Task A_result_over_half_the_size_is_not_kept()
    {
        var cache = new BoundedCache<string, int>(10, v => v);

        cache.Add("half", 5);
        cache.Add("over", 6);

        await Assert.That(cache.TryGet("half", out _)).IsTrue();
        await Assert.That(cache.TryGet("over", out _)).IsFalse();
    }

    [Test]
    public async Task The_oldest_results_go_once_the_newer_generation_fills_twice()
    {
        // Size 10, one each: the newer generation turns older at its sixth result.
        var cache = new BoundedCache<int, int>(10, _ => 1);
        for (var i = 1; i <= 6; i++)
        {
            cache.Add(i, i);
        }

        var afterOne = Found(cache, 1..7);
        for (var i = 7; i <= 12; i++)
        {
            cache.Add(i, i);
        }

        await Assert.That(afterOne).IsEquivalentTo([1, 2, 3, 4, 5, 6]);
        await Assert.That(Found(cache, 1..13)).IsEquivalentTo([7, 8, 9, 10, 11, 12]);
    }

    [Test]
    public async Task A_result_used_again_stays_while_the_others_of_its_generation_go()
    {
        var cache = new BoundedCache<int, int>(10, _ => 1);
        for (var i = 1; i <= 6; i++)
        {
            cache.Add(i, i);
        }

        // Found in the older generation: it moves to the newer.
        cache.TryGet(1, out _);
        for (var i = 7; i <= 11; i++)
        {
            cache.Add(i, i);
        }

        await Assert.That(Found(cache, 1..12)).IsEquivalentTo([1, 7, 8, 9, 10, 11]);
    }

    [Test]
    public async Task A_replaced_result_counts_once()
    {
        // Three adds of b's 4 leave the newer generation at 5 (a and b), not 13: nothing turns
        // over until c, and a is still there.
        var cache = new BoundedCache<string, int>(10, v => v);
        cache.Add("a", 1);
        cache.Add("b", 4);
        cache.Add("b", 4);
        cache.Add("b", 4);
        cache.Add("c", 2);

        await Assert.That(cache.TryGet("a", out _)).IsTrue();
        await Assert.That(cache.TryGet("b", out _)).IsTrue();
        await Assert.That(cache.TryGet("c", out _)).IsTrue();
    }

    [Test]
    public async Task A_removed_result_is_gone_from_the_older_generation_too()
    {
        var cache = new BoundedCache<int, int>(10, _ => 1);
        for (var i = 1; i <= 6; i++)
        {
            cache.Add(i, i);
        }

        cache.Remove(3);

        await Assert.That(Found(cache, 1..7)).IsEquivalentTo([1, 2, 4, 5, 6]);
    }

    [Test]
    public async Task Many_threads_at_once_keep_it_within_its_size()
    {
        var cache = new BoundedCache<int, int>(100, _ => 1);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(() =>
        {
            for (var i = 0; i < 10_000; i++)
            {
                var key = (t * 1000) + (i % 500);
                if (!cache.TryGet(key, out _))
                {
                    cache.Add(key, i);
                }
            }
        })));

        // At most two generations of just over half the size each.
        await Assert.That(Found(cache, 0..8000).Count).IsLessThanOrEqualTo(102);
    }

    // The keys in a range that the cache finds; looking moves them, as any use does.
    private static List<int> Found(BoundedCache<int, int> cache, Range keys) =>
        [.. Enumerable.Range(keys.Start.Value, keys.End.Value - keys.Start.Value).Where(k => cache.TryGet(k, out _))];
}
