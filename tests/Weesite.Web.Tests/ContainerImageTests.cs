using System.Text.RegularExpressions;

namespace Weesite.Web.Tests;

/// <summary>The container images pinned in code, which no bot updates (F-0244).</summary>
internal sealed partial class ContainerImageTests
{
    [Test]
    public async Task The_tests_and_the_apphost_run_the_same_azurite()
    {
        var appHost = await File.ReadAllTextAsync(Path.Combine(RepoPaths.Root, "src", "Weesite.AppHost", "AppHost.cs"));
        var match = AppHostEmulator().Match(appHost);

        await Assert.That(match.Success).IsTrue();
        await Assert.That(TestAzurite.Image).IsEqualTo($"mcr.microsoft.com/azure-storage/azurite:{match.Groups["tag"].Value}@sha256:{match.Groups["digest"].Value}");
    }

    // A tag can be moved to another image; a digest can't (T-0177).
    [Test]
    [Arguments(TestAzurite.Image)]
    [Arguments(EmailTests.MailpitImage)]
    public async Task Test_images_are_pinned_by_digest(string image) =>
        await Assert.That(PinnedByDigest().IsMatch(image)).IsTrue();

    // T-0236: the image runs on linux/amd64 only, so every stage builds for it and the app is
    // restored and published for linux-x64: NuGet's natives for other platforms (Android, iOS,
    // macOS, Windows, other Linux) stay out, as they're in a build without a runtime.
    [Test]
    public async Task The_image_is_built_and_published_for_one_platform()
    {
        var lines = (await File.ReadAllLinesAsync(Path.Combine(RepoPaths.Root, "Containerfile"))).Select(l => l.Trim()).ToList();
        var stages = lines.Where(l => l.StartsWith("FROM ", StringComparison.Ordinal)).ToList();
        var dotnet = lines.Where(l => l.StartsWith("RUN dotnet restore", StringComparison.Ordinal) || l.StartsWith("RUN dotnet publish", StringComparison.Ordinal)).ToList();

        await Assert.That(stages).IsNotEmpty();
        await Assert.That(stages.Where(l => !l.StartsWith("FROM --platform=linux/amd64 ", StringComparison.Ordinal))).IsEmpty();
        await Assert.That(dotnet.Count).IsEqualTo(2);
        await Assert.That(dotnet.Where(l => !l.Contains(" --runtime linux-x64 ", StringComparison.Ordinal))).IsEmpty();
    }

    // F-0325: the image carries Weesite's licence and NOTICE, and the highlighter's third-party
    // notices (its syntaxes', the linked crates' and the added grammars' licences), which the
    // build context lets through.
    [Test]
    public async Task The_image_carries_the_licence_and_the_notices()
    {
        var lines = (await File.ReadAllLinesAsync(Path.Combine(RepoPaths.Root, "Containerfile"))).Select(l => l.Trim()).ToList();
        var ignored = await File.ReadAllLinesAsync(Path.Combine(RepoPaths.Root, ".dockerignore"));
        var highlight = Path.Combine(RepoPaths.Root, "native", "highlight");
        var notices = lines.Where(l => l.StartsWith("&& cp --parents ", StringComparison.Ordinal)).ToList();

        await Assert.That(lines).Contains("COPY LICENSE NOTICE ./licenses/");
        await Assert.That(lines).Contains("COPY --from=highlighter /licenses/ ./licenses/");
        await Assert.That(ignored).Contains("!LICENSE");
        await Assert.That(ignored).Contains("!NOTICE");
        await Assert.That(notices.Count).IsEqualTo(1);
        await Assert.That(notices[0]).IsEqualTo("&& cp --parents SYNTAX-LICENSES.md licenses/*/LICENSE grammars/*/LICENSE /licenses/native/highlight/");
        await Assert.That(File.Exists(Path.Combine(highlight, "SYNTAX-LICENSES.md"))).IsTrue();
        await Assert.That(Directory.GetDirectories(Path.Combine(highlight, "grammars")).Where(d => !File.Exists(Path.Combine(d, "LICENSE")))).IsEmpty();
        await Assert.That(LinkedCrates.Where(c => !File.Exists(Path.Combine(highlight, "licenses", c, "LICENSE")))).IsEmpty();
    }

    // The crates NOTICE names with their licence texts in native/highlight/licenses/.
    private static readonly string[] LinkedCrates = ["syntect", "two-face", "oniguruma", "onig"];

    [GeneratedRegex("""RunAsEmulator\(.*?WithImageTag\("(?<tag>[^"]+)"\)\s*\.WithImageSHA256\("(?<digest>[0-9a-f]{64})"\)""", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex AppHostEmulator();

    [GeneratedRegex("^[^@]+:[^@:/]+@sha256:[0-9a-f]{64}$", RegexOptions.NonBacktracking)]
    private static partial Regex PinnedByDigest();
}
