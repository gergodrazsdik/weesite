using System.Text.RegularExpressions;
using Weesite.Content;

namespace Weesite.Web.Admin;

/// <summary>
/// The audit log in words for the Audit log page (U-53): an action's code as a phrase, the editor's
/// name for their address, and a target's file path as the post or page it is. The log itself keeps
/// the codes, addresses and paths, which the CSV download has as they are.
/// </summary>
internal static partial class AuditText
{
    private static readonly Dictionary<string, string> Actions = new(StringComparer.Ordinal)
    {
        [AuditActions.SignIn] = "Signed in",
        [AuditActions.SignInRefused] = "Sign-in refused",
        [AuditActions.SignOut] = "Signed out",
        [AuditActions.SignOutEverywhere] = "Signed out everywhere",
        [AuditActions.ItemCreated] = "Created",
        [AuditActions.ItemSaved] = "Saved",
        [AuditActions.ItemRestored] = "Restored an earlier version",
        [AuditActions.ItemEdited] = "Edited",
        [AuditActions.ChangesSaved] = "Saved changes, not public yet",
        [AuditActions.ChangesPublished] = "Published changes",
        [AuditActions.ChangesDiscarded] = "Discarded changes",
        [AuditActions.ChangesScheduled] = "Scheduled changes",
        [AuditActions.ChangesUnscheduled] = "Took the time off changes",
        [AuditActions.StatusPublished] = "Published",
        [AuditActions.StatusDraft] = "Made a draft",
        [AuditActions.StatusScheduled] = "Scheduled",
        [AuditActions.StatusArchived] = "Archived",
        [AuditActions.PublishConfirmed] = "Confirmed publishing",
        [AuditActions.PublishDeclined] = "Declined publishing",
        [AuditActions.PublishNotAsked] = "Couldn't ask before publishing",
        [AuditActions.ContentDeleted] = "Deleted for good",
        [AuditActions.MediaUploaded] = "Uploaded a file",
        [AuditActions.MediaReplaced] = "Replaced a file",
        [AuditActions.MediaDeleted] = "Deleted a file",
        [AuditActions.MediaArchived] = "Archived a file",
        [AuditActions.MediaUnarchived] = "Brought back a file",
        [AuditActions.MediaDescribed] = "Described an image",
        [AuditActions.UploadAddress] = "Got an upload address",
        [AuditActions.PreviewLink] = "Made a preview link",
        [AuditActions.SettingsChanged] = "Changed the site settings",
        [AuditActions.MenuChanged] = "Changed the menu",
        [AuditActions.ThemeChanged] = "Changed the colour theme",
        [AuditActions.TagsChanged] = "Changed the tags",
        [AuditActions.TagsSaved] = "Changed an item's tags",
        [AuditActions.ProfileSaved] = "Saved a profile",
        [AuditActions.EditorAdded] = "Added an editor",
        [AuditActions.EditorRoleChanged] = "Changed an editor's role",
        [AuditActions.EditorRemoved] = "Removed an editor",
        [AuditActions.EditorInvited] = "Sent an invitation",
        [AuditActions.EditorInviteFailed] = "Invitation not sent",
        [AuditActions.CommentApproved] = "Approved a comment",
        [AuditActions.CommentRejected] = "Rejected a comment",
        [AuditActions.CommentRemoved] = "Removed a comment",
        [AuditActions.CommentDeleted] = "Deleted a comment",
        [AuditActions.MessageDeleted] = "Deleted a message",
        [AuditActions.MessagesDeletedRead] = "Deleted the read messages",
        [AuditActions.BackupDownloaded] = "Downloaded a backup",
        [AuditActions.BackupImported] = "Imported a backup",
        [AuditActions.SiteReset] = "Reset the site",
        [AuditActions.AuditExported] = "Downloaded the audit log",
        [AuditActions.ReindexRequested] = "Asked for a new search index",
        [AuditActions.OAuthGrant] = "Connected an app",
        [AuditActions.OAuthDenied] = "Refused an app",
        [AuditActions.OAuthRevoke] = "Revoked an app",
        [AuditActions.OAuthGrantEnded] = "An app's access ended",
        [AuditActions.OAuthCodeReuse] = "Revoked an app: a sign-in code was used twice",
        [AuditActions.OAuthRefreshReuse] = "Revoked an app: an old token was used again",
    };

    /// <summary>Gets whether a code (without <see cref="AuditActions.ByApp"/>) has a phrase of its own.</summary>
    /// <param name="code">The code.</param>
    /// <returns>Whether it's known.</returns>
    public static bool Knows(string code) => Actions.ContainsKey(code);

    /// <summary>Gets an action in words: <c>media-uploaded</c> is "Uploaded a file", and one an app did says so.</summary>
    /// <param name="action">The action's code.</param>
    /// <returns>The words; for a code this doesn't know, the code with spaces, capitalized.</returns>
    public static string Action(string action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var byApp = action.StartsWith(AuditActions.ByApp, StringComparison.Ordinal);
        var code = byApp ? action[AuditActions.ByApp.Length..] : action;
        var words = Actions.TryGetValue(code, out var known) ? known
            : code.Length == 0 ? action
            : char.ToUpperInvariant(code[0]) + code[1..].Replace('-', ' ');
        return byApp ? words + " (through an app)" : words;
    }

    /// <summary>Gets the name an editor's address stands for: their author profile's, or none.</summary>
    /// <param name="site">The site settings, with the profiles.</param>
    /// <param name="actor">Who, as the log has it: an address, or such as <c>(not an editor)</c>.</param>
    /// <returns>The name, or null when there's no profile with one.</returns>
    public static string? NameOf(SiteSettings site, string actor)
    {
        ArgumentNullException.ThrowIfNull(site);
        return actor is { Length: > 0 } && actor.Contains('@', StringComparison.Ordinal)
            && site.FindAuthor(EditorRights.AuthorId(actor))?.Name is { Length: > 0 } name
                ? name
                : null;
    }

    /// <summary>A target as the page shows it.</summary>
    /// <param name="Text">The words: a post's or page's title, or the target as it was written.</param>
    /// <param name="Path">The source path, when the words are a title.</param>
    /// <param name="Edit">The editor's address of the post or page, when it's still there.</param>
    /// <param name="App">The app it was done through, if any.</param>
    internal sealed record Target(string Text, string? Path, string? Edit, string? App);

    /// <summary>Reads a target: a post's or page's path becomes its title, a comment says whose post,
    /// a profile whose, and an app's name comes apart.</summary>
    /// <param name="catalog">The content.</param>
    /// <param name="target">The target as the log has it.</param>
    /// <returns>The target to show; null for none.</returns>
    public static Target? Read(ContentCatalog catalog, string? target)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        string? app = null;
        var text = target;
        if (ViaApp().Match(text) is { Success: true } via)
        {
            app = via.Groups["app"].Value;
            text = text[..via.Index];
        }

        // A comment: the post's path, then # and the comment's ID.
        var comment = false;
        if (text.IndexOf('#', StringComparison.Ordinal) is > 0 and var hash && IsSourcePath(text[..hash]))
        {
            text = text[..hash];
            comment = true;
        }

        if (IsSourcePath(text))
        {
            var item = catalog.Posts.Concat(catalog.Pages).Concat(catalog.Unpublished).FirstOrDefault(i => i.SourcePath == text);
            if (item is not null)
            {
                return new Target(comment ? $"A comment on “{item.Title}”" : $"“{item.Title}”", text, "/admin/edit?path=" + Uri.EscapeDataString(text), app);
            }

            return new Target(comment ? "A comment on " + text : text, null, null, app);
        }

        if (Profile().Match(text) is { Success: true } profile
            && catalog.Site.FindAuthor(profile.Groups["id"].Value)?.Name is { Length: > 0 } name)
        {
            return new Target($"{name}'s profile", null, null, app);
        }

        return new Target(text, null, null, app);
    }

    private static bool IsSourcePath(string text) =>
        (text.StartsWith("posts/", StringComparison.Ordinal) || text.StartsWith("pages/", StringComparison.Ordinal))
        && text.EndsWith(".md", StringComparison.Ordinal)
        && !text.Contains(' ', StringComparison.Ordinal);

    [GeneratedRegex(@" \(via (?<app>[^()]+)\)$")]
    private static partial Regex ViaApp();

    [GeneratedRegex(@"^authors\.json \((?<id>[^()]+)\)$")]
    private static partial Regex Profile();
}
