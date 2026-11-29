using System.Text.Json;
using Weesite.Web.Theming;

namespace Weesite.Web.Tests;

/// <summary>
/// The theme's contrast check against the cases the theme editor's script is tested with
/// (<c>tests/scripts/contrast-vectors.json</c>, read by <c>theme-colours.test.js</c> too): the
/// server writes the table the page loads with and the script redraws it as colours change, so the
/// two can't drift apart in reading a colour, the ratio or the texts.
/// </summary>
internal sealed class ContrastVectorTests
{
    private static readonly string File = Path.Combine(RepoPaths.Root, "tests", "scripts", "contrast-vectors.json");

    [Test]
    public async Task A_colour_reads_as_the_script_reads_it()
    {
        using var vectors = await ReadAsync();
        var cases = vectors.RootElement.GetProperty("normalize").EnumerateArray().ToList();

        await Assert.That(cases).IsNotEmpty();
        foreach (var vector in cases)
        {
            var value = vector.GetProperty("value").GetString();
            await Assert.That(ThemePalette.NormalizeHex(value)).IsEqualTo(vector.GetProperty("normalized").GetString()).Because(value ?? "null");
        }
    }

    [Test]
    public async Task The_ratio_and_its_text_are_the_scripts()
    {
        using var vectors = await ReadAsync();
        var cases = vectors.RootElement.GetProperty("contrast").EnumerateArray().ToList();

        await Assert.That(cases).IsNotEmpty();
        foreach (var vector in cases)
        {
            var (foreground, background) = (vector.GetProperty("foreground").GetString()!, vector.GetProperty("background").GetString()!);
            var ratio = ThemePalette.Ratio(foreground, background);
            await Assert.That(ratio).IsNotNull().Because($"{foreground} on {background}");
            await Assert.That(ratio!.Value).IsEqualTo(vector.GetProperty("ratio").GetDouble()).Within(1e-9).Because($"{foreground} on {background}");
            await Assert.That(ThemePalette.RatioText(ratio.Value)).IsEqualTo(vector.GetProperty("text").GetString()).Because($"{foreground} on {background}");
        }
    }

    [Test]
    public async Task A_minimum_reads_as_the_script_writes_it()
    {
        using var vectors = await ReadAsync();
        var cases = vectors.RootElement.GetProperty("minimums").EnumerateArray().ToList();

        await Assert.That(cases).IsNotEmpty();
        foreach (var vector in cases)
        {
            await Assert.That(ThemePalette.MinimumText(vector.GetProperty("minimum").GetDouble())).IsEqualTo(vector.GetProperty("text").GetString());
        }

        // Every minimum the check uses is among them.
        var minimums = cases.Select(c => c.GetProperty("minimum").GetDouble()).ToHashSet();
        await Assert.That(ThemePalette.Pairs.Select(p => p.Minimum).Where(m => !minimums.Contains(m))).IsEmpty();
    }

    private static async Task<JsonDocument> ReadAsync() => JsonDocument.Parse(await System.IO.File.ReadAllTextAsync(File));
}
