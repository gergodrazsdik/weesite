using Weesite.Content.Media;

namespace Weesite.Content.Tests;

/// <summary>Which media file an address names (T-0207): one rule for the settings, the renderer and the tools.</summary>
internal sealed class MediaAddressTests
{
    [Test]
    [Arguments("/media/1a2b3c4d5e6f-sea.jpg", "1a2b3c4d5e6f-sea.jpg")]
    [Arguments("/media/", null)]
    [Arguments("/media/.", null)]
    [Arguments("/media/..", null)]
    [Arguments("/media/a/b.jpg", null)]
    [Arguments("/media/a\\b.jpg", null)]
    [Arguments("/media/a%2Fb.jpg", null)]
    [Arguments("/media/sea.jpg?v=2", null)]
    [Arguments("/media/sea.jpg#top", null)]
    [Arguments("/mediax/sea.jpg", null)]
    [Arguments("media/sea.jpg", null)]
    [Arguments("https://example.com/media/sea.jpg", null)]
    [Arguments(null, null)]
    public async Task An_address_names_a_media_file_only_exactly(string? address, string? name) =>
        await Assert.That(MediaAddress.NameOf(address)).IsEqualTo(name);

    [Test]
    [Arguments("/media/1a2b3c4d5e6f-report.pdf#page=2", "1a2b3c4d5e6f-report.pdf")]
    [Arguments("/media/1a2b3c4d5e6f-sea.jpg?v=2", "1a2b3c4d5e6f-sea.jpg")]
    [Arguments("/media/a/b.jpg?v=2", null)]
    public async Task A_link_names_its_file_without_its_query_or_fragment(string link, string? name) =>
        await Assert.That(MediaAddress.NameOfLink(link)).IsEqualTo(name);

    [Test]
    public async Task A_name_makes_its_address() =>
        await Assert.That(MediaAddress.Of("1a2b3c4d5e6f-sea.jpg")).IsEqualTo("/media/1a2b3c4d5e6f-sea.jpg");
}
