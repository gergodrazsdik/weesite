using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Weesite.Web.Admin;
using Weesite.Web.Agents;

namespace Weesite.Web.Tests;

/// <summary>
/// Replacing a file over MCP (F-0143) when public items use it (F-0315, Q-0015): it changes what
/// visitors see at once, so it needs the publishing grant, and asks first when the editor chose
/// so; a file only drafts use stays replaceable with less.
/// </summary>
internal sealed class McpReplaceMediaTests
{
    // In a published post, notes-on-static-rendering.
    private const string Sample = "b368a21f9e93-sample.png";

    // In a draft only, the Hudson Hornet post.
    private const string DraftsImage = "bfaa4bf486ae-classic-car.jpg";
    private const string Draft = "posts/a-1952-hudson-hornet-in-quebec-city.md";
    private const string Published = "posts/notes-on-static-rendering.md";

    private static readonly string Lake = Path.Combine(SiteFactory.SeedPath, "media", "06bd645d47dc-lake-trail.jpg");

    [Test]
    [Arguments("drafts")]
    [Arguments("edit")]
    public async Task An_app_that_may_not_publish_cant_replace_a_file_a_published_post_uses(string choice)
    {
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: choice);

        var replaced = await mcp.CallToolAsync("replace_media", await ReplaceAsync(Sample));
        var address = await mcp.CallToolAsync("create_media_upload", new Dictionary<string, object?> { ["fileName"] = "lake.jpg", ["replaces"] = Sample });

        foreach (var result in new[] { replaced, address })
        {
            await Assert.That(result.IsError).IsTrue();
            await Assert.That(McpEditorTests.Text(result)).Contains("this app may not publish").And.Contains("An editor replaces it in /admin");
        }

        await Assert.That(Directory.GetFiles(Path.Combine(copy.Root, "media"), "*-lake.jpg")).IsEmpty();
        await Assert.That(await File.ReadAllTextAsync(PostFile(copy, Published))).Contains("/media/" + Sample);
    }

    [Test]
    [Arguments("drafts")]
    [Arguments("edit")]
    public async Task A_file_only_drafts_use_stays_replaceable_without_publishing(string choice)
    {
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: choice);

        var replaced = await mcp.CallToolAsync("replace_media", await ReplaceAsync(DraftsImage));

        await Assert.That(replaced.IsError).IsNotEqualTo(true);
        var result = JsonElement.Parse(McpEditorTests.Text(replaced));
        await Assert.That(result.GetProperty("updated").EnumerateArray().Select(p => p.GetString()!)).IsEquivalentTo([Draft]);
        await Assert.That(await File.ReadAllTextAsync(PostFile(copy, Draft))).DoesNotContain("/media/" + DraftsImage);
    }

    [Test]
    public async Task A_public_items_pending_changes_count_as_its_use()
    {
        // ADR 0013: the replacement saves the pending copy and the public one alike.
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        await using var mcp = await McpEditorTests.ConnectAsync(site, choice: "edit");
        var read = JsonElement.Parse(McpEditorTests.Text(await mcp.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Published })));
        var saved = await mcp.CallToolAsync("update_item", new Dictionary<string, object?>
        {
            ["path"] = Published,
            ["version"] = read.GetProperty("version").GetString(),
            ["markdown"] = read.GetProperty("markdown").GetString() + $"\n![A car](/media/{DraftsImage})\n",
        });

        var replaced = await mcp.CallToolAsync("replace_media", await ReplaceAsync(DraftsImage));

        await Assert.That(JsonElement.Parse(McpEditorTests.Text(saved)).GetProperty("pendingChanges").GetBoolean()).IsTrue();
        await Assert.That(replaced.IsError).IsTrue();
        await Assert.That(McpEditorTests.Text(replaced)).Contains(MediaUploads.PublicNeedsPublishing);
    }

    [Test]
    public async Task An_app_allowed_to_publish_replaces_a_file_a_published_post_uses()
    {
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        var asked = new List<string>();
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true, handlers: Answering(asked, "accept"));

        var replaced = await mcp.CallToolAsync("replace_media", await ReplaceAsync(Sample));

        await Assert.That(replaced.IsError).IsNotEqualTo(true);
        await Assert.That(asked).IsEmpty();
        await Assert.That(await File.ReadAllTextAsync(PostFile(copy, Published))).DoesNotContain("/media/" + Sample).And.Contains("-lake.jpg");
    }

    [Test]
    public async Task With_ask_first_replacing_a_file_public_items_use_asks_and_a_decline_changes_nothing()
    {
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        var asked = new List<string>();
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true, ask: true, handlers: Answering(asked, "decline", "accept"));
        await using var cannotAsk = await McpEditorTests.ConnectAsync(site, publish: true, ask: true);
        var arguments = await ReplaceAsync(Sample);

        var notAsked = await cannotAsk.CallToolAsync("replace_media", arguments);
        var declined = await mcp.CallToolAsync("replace_media", arguments);
        var unchanged = await File.ReadAllTextAsync(PostFile(copy, Published));
        var confirmed = await mcp.CallToolAsync("replace_media", arguments);

        await Assert.That(McpEditorTests.Text(notAsked)).Contains(PublishConfirmations.CannotAskReplace);
        await Assert.That(McpEditorTests.Text(declined)).Contains($"You declined in the app, so {Sample} wasn't replaced. Nothing changed.");
        await Assert.That(unchanged).Contains("/media/" + Sample);
        await Assert.That(confirmed.IsError).IsNotEqualTo(true);
        await Assert.That(await File.ReadAllTextAsync(PostFile(copy, Published))).DoesNotContain("/media/" + Sample);
        var question = $"Replace {Sample} with lake.jpg? 1 public post or page uses it, so visitors see the new file at once.";
        await Assert.That(asked).IsEquivalentTo([question, question]);
        await Assert.That(mcp.ServerInstructions).Contains("replace_media before it replaces a file public items use");
        var audit = await site.Services.GetRequiredService<IAuditLog>().LatestAsync(20, CancellationToken.None);
        await Assert.That(audit.Count(e => e.Action == "mcp-publish-not-asked" && e.Target == Sample + " (replace, via Test app)")).IsEqualTo(1);
        await Assert.That(audit.Count(e => e.Action == "mcp-publish-declined" && e.Target == Sample + " (replace, via Test app)")).IsEqualTo(1);
        await Assert.That(audit.Count(e => e.Action == "mcp-publish-confirmed" && e.Target == Sample + " (replace, via Test app)")).IsEqualTo(1);
        await Assert.That(audit.Count(e => e.Action == "mcp-media-replaced")).IsEqualTo(1);
    }

    [Test]
    public async Task With_ask_first_an_address_that_replaces_asks_when_it_is_made()
    {
        // Nobody can be asked when the file comes, so the question comes with the address.
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        var asked = new List<string>();
        await using var mcp = await McpEditorTests.ConnectAsync(site, publish: true, ask: true, handlers: Answering(asked, "accept"));

        var address = await mcp.CallToolAsync("create_media_upload", new Dictionary<string, object?> { ["fileName"] = "lake.jpg", ["replaces"] = Sample });
        using var response = await PutAsync(site, address, await File.ReadAllBytesAsync(Lake));

        await Assert.That(asked).IsEquivalentTo([$"Replace {Sample} with lake.jpg? 1 public post or page uses it, so visitors see the new file at once."]);
        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        await Assert.That(await File.ReadAllTextAsync(PostFile(copy, Published))).DoesNotContain("/media/" + Sample);
    }

    [Test]
    public async Task An_address_made_for_a_file_drafts_use_checks_its_public_uses_again_at_upload()
    {
        // The draft goes public after the addresses were made: the edit grant may not replace it
        // now, and ask-first wasn't asked.
        using var copy = Copy();
        await using var site = new OAuthSite(contentPath: copy.Root);
        var asked = new List<string>();
        await using var editing = await McpEditorTests.ConnectAsync(site, choice: "edit");
        await using var askFirst = await McpEditorTests.ConnectAsync(site, publish: true, ask: true, handlers: Answering(asked, "accept"));
        await using var publishing = await McpEditorTests.ConnectAsync(site, publish: true);
        var replacing = new Dictionary<string, object?> { ["fileName"] = "lake.jpg", ["replaces"] = DraftsImage };
        var editAddress = await editing.CallToolAsync("create_media_upload", replacing);
        var askAddress = await askFirst.CallToolAsync("create_media_upload", replacing);

        var version = JsonElement.Parse(McpEditorTests.Text(await publishing.CallToolAsync("get_item", new Dictionary<string, object?> { ["path"] = Draft }))).GetProperty("version").GetString();
        var published = await publishing.CallToolAsync("set_status", new Dictionary<string, object?> { ["path"] = Draft, ["version"] = version, ["status"] = "published" });
        using var editPut = await PutAsync(site, editAddress, await File.ReadAllBytesAsync(Lake));
        using var askPut = await PutAsync(site, askAddress, await File.ReadAllBytesAsync(Lake));

        await Assert.That(asked).IsEmpty();
        await Assert.That(published.IsError).IsNotEqualTo(true);
        await Assert.That(editPut.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await editPut.Content.ReadAsStringAsync()).Contains("this app may not publish");
        await Assert.That(askPut.StatusCode).IsEqualTo(HttpStatusCode.Forbidden);
        await Assert.That(await askPut.Content.ReadAsStringAsync()).Contains("Ask for a new address with create_media_upload, which asks first");
        await Assert.That(Directory.GetFiles(Path.Combine(copy.Root, "media"), "*-lake.jpg")).IsEmpty();
    }

    // The sample site with the two images these tests replace.
    private static SiteCopy Copy()
    {
        var copy = new SiteCopy();
        Directory.CreateDirectory(Path.Combine(copy.Root, "media"));
        foreach (var name in new[] { Sample, DraftsImage })
        {
            File.Copy(Path.Combine(SiteFactory.SeedPath, "media", name), Path.Combine(copy.Root, "media", name));
        }

        return copy;
    }

    private static string PostFile(SiteCopy copy, string path) => Path.Combine(copy.Root, "content", path);

    private static async Task<Dictionary<string, object?>> ReplaceAsync(string name) => new()
    {
        ["name"] = name,
        ["fileName"] = "lake.jpg",
        ["contentBase64"] = Convert.ToBase64String(await File.ReadAllBytesAsync(Lake)),
    };

    // An MCP client whose user gives these answers in turn, and then the last one.
    private static McpClientHandlers Answering(List<string> asked, params string[] answers)
    {
        var queue = new Queue<string>(answers);
        return new()
        {
            ElicitationHandler = (request, _) =>
            {
                asked.Add(request!.Message);
                return ValueTask.FromResult(new ElicitResult { Action = queue.Count > 1 ? queue.Dequeue() : queue.Peek() });
            },
        };
    }

    // Sends a file to an upload address, as the curl command it comes with does.
    private static async Task<HttpResponseMessage> PutAsync(OAuthSite site, CallToolResult address, byte[] data)
    {
        var made = JsonElement.Parse(McpEditorTests.Text(address));
        using var http = site.Client(role: null);
        using var request = new HttpRequestMessage(HttpMethod.Put, new Uri(MediaUploads.Path, UriKind.Relative))
        {
            Headers = { Authorization = AuthenticationHeaderValue.Parse(made.GetProperty("authorization").GetString()!) },
            Content = new ByteArrayContent(data),
        };
        return await http.SendAsync(request);
    }
}
