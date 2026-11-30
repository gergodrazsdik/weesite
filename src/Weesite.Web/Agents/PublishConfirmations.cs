using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Weesite.Web.Admin;
using Weesite.Web.Agents.OAuth;

namespace Weesite.Web.Agents;

/// <summary>What a confirmation to publish is for: one grant, one item at one version (or one stored file, F-0315), one change.</summary>
/// <param name="GrantId">The grant of the app that asked.</param>
/// <param name="Path">The item, or the stored file a replacement is for.</param>
/// <param name="Version">Its version when the editor was asked; for a file, its state and the file that replaces it.</param>
/// <param name="Status"><c>published</c>, <c>scheduled</c>, <c>changes</c> (publish_changes) or <c>replace</c> (a file public items use).</param>
/// <param name="PublishAt">For scheduled: when, in UTC, round-trip format.</param>
/// <param name="ExpiresAt">When the question stops being answerable.</param>
internal sealed record PublishQuestion(string GrantId, string Path, string Version, string Status, string? PublishAt, DateTimeOffset ExpiresAt);

/// <summary>
/// Asks the editor in their app before <c>set_status</c> publishes or schedules,
/// <c>publish_changes</c> publishes a public item's pending changes (ADR 0013), or
/// <c>replace_media</c> and <c>create_media_upload</c> replace a file public items use (F-0315),
/// when they chose so on the consent page (T-0198). The server is stateless, so it asks through
/// MCP's multi round-trip requests (MRTR): the first call answers with an elicitation for the
/// client to show and a request state, and the client calls again with the editor's answer and
/// that state. The state is a Data Protection payload bound to the grant, the item (or file), its
/// version and the change, for ten minutes: it can't be made up, moved to another item or change,
/// or used again once the item has changed. An app's own client could answer for the editor, so
/// this is a convenience; the consent's levels are what limit an app.
/// </summary>
internal sealed class PublishConfirmations(IDataProtectionProvider protection, IAuditLog audit, TimeProvider time)
{
    /// <summary>How long the editor has to answer.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    /// <summary>The input request's key.</summary>
    public const string Key = "confirm_publish";

    /// <summary>The change <c>publish_changes</c> asks about: a public item's pending changes (ADR 0013).</summary>
    public const string Changes = "changes";

    /// <summary>The change <c>replace_media</c> and <c>create_media_upload</c> ask about: replacing a file public items use (F-0315).</summary>
    public const string Replace = "replace";

    /// <summary>The refusal when the app can't ask.</summary>
    public const string CannotAsk =
        "You asked to be asked in the app before anything is published, and this app can't ask you: it doesn't support MCP elicitation. Publish or schedule it in /admin, or connect the app again without that option.";

    /// <summary>The refusal when the app can't ask before replacing a file public items use (F-0315).</summary>
    public const string CannotAskReplace =
        "Public posts or pages use this file, so replacing it changes what visitors see, and you asked to be asked in the app first; this app can't ask you: it doesn't support MCP elicitation. Replace it in /admin, under Media, or connect the app again without that option.";

    private readonly IDataProtector _protector = protection.CreateProtector("Weesite.PublishConfirmations.v1");

    /// <summary>
    /// Asks the editor, or reads their answer: returns when they confirmed, throws
    /// <see cref="InputRequiredException"/> to ask, and <see cref="McpException"/> when they declined
    /// or the answer isn't valid for this change.
    /// </summary>
    /// <param name="server">The request's server, for what the client supports.</param>
    /// <param name="request">The tool call, with the request state and the answer on a retry.</param>
    /// <param name="user">The editor, signed in with the app's token.</param>
    /// <param name="path">The item.</param>
    /// <param name="version">The version it's saved at, which is the stored one.</param>
    /// <param name="title">Its title, for the question.</param>
    /// <param name="status"><c>published</c>, <c>scheduled</c>, or <see cref="Changes"/> for pending changes.</param>
    /// <param name="publishAt">For scheduled, and for scheduled changes (T-0235): when.</param>
    /// <returns>A task that completes when the editor confirmed.</returns>
    public Task ConfirmAsync(McpServer server, RequestContext<CallToolRequestParams> request, ClaimsPrincipal user, string path, string version, string title, string status, DateTimeOffset? publishAt)
    {
        var at = publishAt?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var changes = status == Changes;
        var scheduling = publishAt is not null;
        var tool = changes ? (scheduling ? "schedule_changes" : "publish_changes") : "set_status";
        var done = scheduling ? "scheduled" : "published";

        // After an answer that didn't reach the app, its retry meets the version the change made
        // (F-0323): the change may have happened, so the app reads the item rather than being told nothing did.
        var moved = changes
            ? $"The item or its changes changed since you were asked, or this confirmation was used already, perhaps by a call whose answer didn't reach you, so the changes may be {(scheduling ? "scheduled" : "public")} now: read the item with get_item to check{(scheduling ? "" : " (pendingChanges is false once they're published)")}. If they aren't, call {tool} again to be asked about their current version."
            : $"The item changed since you were asked, or this confirmation was used already, perhaps by a call whose answer didn't reach you, so it may be {done} now: read it with get_item to check. If it isn't, call {tool} again to be asked about the current version.";
        var declined = changes
            ? $"You declined in the app, so the changes to '{title}' weren't {done}. Nothing changed."
            : $"You declined in the app, so '{title}' wasn't {done}. Nothing changed.";
        var message = changes
            ? publishAt is { } changesAt
                ? $"Schedule the changes to '{title}' for {changesAt.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC?"
                : $"Publish the changes to '{title}' now?"
            : publishAt is { } when
                ? $"Schedule '{title}' for {when.ToUniversalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)} UTC?"
                : $"Publish '{title}' now?";
        return AskAsync(server, request, user, new Asking(path, version, status, at, tool, message, declined, moved, CannotAsk));
    }

    /// <summary>
    /// Asks the editor before an app replaces a file that public posts or pages use (F-0315), as
    /// <see cref="ConfirmAsync"/> asks before publishing: bound to the file, its version and the
    /// file that replaces it.
    /// </summary>
    /// <param name="server">The request's server, for what the client supports.</param>
    /// <param name="request">The tool call, with the request state and the answer on a retry.</param>
    /// <param name="user">The editor, signed in with the app's token.</param>
    /// <param name="name">The stored file's name.</param>
    /// <param name="version">Its version, from <see cref="MediaUploads.ReplaceVersion"/>.</param>
    /// <param name="fileName">The new file's name, for the question.</param>
    /// <param name="publicUses">How many public posts and pages use the file, for the question.</param>
    /// <param name="tool"><c>replace_media</c>, or <c>create_media_upload</c> for an address that replaces.</param>
    /// <returns>A task that completes when the editor confirmed.</returns>
    public Task ConfirmReplaceAsync(McpServer server, RequestContext<CallToolRequestParams> request, ClaimsPrincipal user, string name, string version, string fileName, int publicUses, string tool)
    {
        var uses = publicUses == 1 ? "1 public post or page uses it" : $"{publicUses} public posts and pages use it";
        var message = $"Replace {name} with {fileName}? {uses}, so visitors see the new file at once.";
        var declined = tool == "create_media_upload"
            ? $"You declined in the app, so no address to replace {name} was made. Nothing changed."
            : $"You declined in the app, so {name} wasn't replaced. Nothing changed.";
        var moved = $"{name} changed since you were asked, or this confirmation was used already, perhaps by a call whose answer didn't reach you, so it may be replaced now: check with list_media, which no longer lists a replaced file. If it's still there, call {tool} again to be asked again.";
        return AskAsync(server, request, user, new Asking(name, version, Replace, null, tool, message, declined, moved, CannotAskReplace));
    }

    /// <summary>Protects a question as the request state.</summary>
    /// <param name="question">The question.</param>
    /// <returns>The state.</returns>
    internal string Protect(PublishQuestion question) => _protector.Protect(JsonSerializer.Serialize(question));

    /// <summary>Reads a request state: null when it isn't one of ours, or has expired.</summary>
    /// <param name="state">The state the client sent back.</param>
    /// <returns>The question, or null.</returns>
    internal PublishQuestion? Read(string state)
    {
        try
        {
            var question = JsonSerializer.Deserialize<PublishQuestion>(_protector.Unprotect(state));
            return question is not null && question.ExpiresAt > time.GetUtcNow() ? question : null;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException or JsonException)
        {
            return null;
        }
    }

    private async Task AskAsync(McpServer server, RequestContext<CallToolRequestParams> request, ClaimsPrincipal user, Asking asking)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(user);
        var grantId = user.FindFirstValue(EditorBearerHandler.GrantClaim) ?? throw new McpException("Not signed in.");
        var target = $"{asking.Path} ({asking.Status}, via {EditorPrincipal.App(user)})";

        // The retry, with the editor's answer.
        if (request.Params?.RequestState is { } state)
        {
            var question = Read(state)
                ?? throw new McpException($"This confirmation isn't valid, or the 10 minutes to answer it are over: call {asking.Tool} again to be asked again. Nothing changed.");
            if (question.GrantId != grantId || question.Path != asking.Path || question.Status != asking.Status || question.PublishAt != asking.At)
            {
                throw new McpException($"This confirmation is for another item or another change: call {asking.Tool} again to be asked about this one. Nothing changed.");
            }

            // Every save makes a new version, so an answer is used once.
            if (question.Version != asking.Version)
            {
                throw new McpException(asking.Moved);
            }

            var answer = request.Params.InputResponses?.TryGetValue(Key, out var response) == true
                ? response.Deserialize(InputResponse.ElicitResultJsonTypeInfo)
                : null;
            if (answer?.IsAccepted == true)
            {
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(user), AuditActions.ByApp + AuditActions.PublishConfirmed, target), CancellationToken.None);
                return;
            }

            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(user), AuditActions.ByApp + AuditActions.PublishDeclined, target), CancellationToken.None);
            throw new McpException(asking.Declined);
        }

        // The first call: ask, if the client can.
        if (!server.IsMrtrSupported || server.ClientCapabilities?.Elicitation?.Form is null)
        {
            await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(user), AuditActions.ByApp + AuditActions.PublishNotAsked, target), CancellationToken.None);
            throw new McpException(asking.CannotAsk);
        }

        throw new InputRequiredException(
            new Dictionary<string, InputRequest>
            {
                [Key] = InputRequest.ForElicitation(new ElicitRequestParams { Message = asking.Message, RequestedSchema = new() }),
            },
            Protect(new PublishQuestion(grantId, asking.Path, asking.Version, asking.Status, asking.At, time.GetUtcNow() + Lifetime)));
    }

    // What to ask, and what to say on each answer.
    private sealed record Asking(string Path, string Version, string Status, string? At, string Tool, string Message, string Declined, string Moved, string CannotAsk);
}
