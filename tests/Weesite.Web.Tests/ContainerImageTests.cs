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

    [GeneratedRegex("""RunAsEmulator\(.*?WithImageTag\("(?<tag>[^"]+)"\)\s*\.WithImageSHA256\("(?<digest>[0-9a-f]{64})"\)""", RegexOptions.Singleline | RegexOptions.NonBacktracking)]
    private static partial Regex AppHostEmulator();

    [GeneratedRegex("^[^@]+:[^@:/]+@sha256:[0-9a-f]{64}$", RegexOptions.NonBacktracking)]
    private static partial Regex PinnedByDigest();
}
