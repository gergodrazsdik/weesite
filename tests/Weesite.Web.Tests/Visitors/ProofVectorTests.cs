using System.Text.Json;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// The proof of work's keys against the ones the browser's derivation is tested with
/// (<c>tests/scripts/proof-vectors.json</c>, read by <c>visitor-proof-kdf.test.js</c> too), so the
/// server and the browser can't drift apart (T-0223).
/// </summary>
internal sealed class ProofVectorTests
{
    [Test]
    public async Task The_server_derives_the_keys_the_browser_is_tested_with()
    {
        using var vectors = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(RepoPaths.Root, "tests", "scripts", "proof-vectors.json")));
        var root = vectors.RootElement;
        var cases = root.GetProperty("vectors").EnumerateArray().ToList();

        await Assert.That(root.GetProperty("iterations").GetInt32()).IsEqualTo(ProofOfWork.Iterations);
        await Assert.That(cases).IsNotEmpty();
        foreach (var vector in cases)
        {
            await Assert.That(ProofOfWork.HashOf(vector.GetProperty("salt").GetString()!, vector.GetProperty("number").GetInt32()))
                .IsEqualTo(vector.GetProperty("derived").GetString());
        }
    }
}
