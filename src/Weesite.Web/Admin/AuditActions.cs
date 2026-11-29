namespace Weesite.Web.Admin;

/// <summary>
/// The audit log's action codes (T-0213), one constant each, so a code is written the same
/// everywhere and <see cref="AuditText"/> has a phrase for each (a test checks). The log keeps the
/// codes, and the CSV download has them as they are: never change one that's been written.
/// </summary>
internal static class AuditActions
{
    /// <summary>Put before a code for what an app did through the editor MCP endpoint: <c>mcp-item-saved</c>.</summary>
    public const string ByApp = "mcp-";

    /// <summary>Put before a status's name for a change of status: <c>status-published</c>.</summary>
    public const string StatusPrefix = "status-";

    /// <summary><c>sign-in</c>: "Signed in".</summary>
    public const string SignIn = "sign-in";

    /// <summary><c>sign-in-refused</c>: "Sign-in refused".</summary>
    public const string SignInRefused = "sign-in-refused";

    /// <summary><c>sign-out</c>: "Signed out".</summary>
    public const string SignOut = "sign-out";

    /// <summary><c>sign-out-everywhere</c>: "Signed out everywhere".</summary>
    public const string SignOutEverywhere = "sign-out-everywhere";

    /// <summary><c>item-created</c>: "Created".</summary>
    public const string ItemCreated = "item-created";

    /// <summary><c>item-saved</c>: "Saved".</summary>
    public const string ItemSaved = "item-saved";

    /// <summary><c>item-restored</c>: "Restored an earlier version".</summary>
    public const string ItemRestored = "item-restored";

    /// <summary><c>item-edited</c>: "Edited".</summary>
    public const string ItemEdited = "item-edited";

    /// <summary><c>changes-saved</c>: "Saved changes, not public yet".</summary>
    public const string ChangesSaved = "changes-saved";

    /// <summary><c>changes-published</c>: "Published changes".</summary>
    public const string ChangesPublished = "changes-published";

    /// <summary><c>changes-discarded</c>: "Discarded changes".</summary>
    public const string ChangesDiscarded = "changes-discarded";

    /// <summary><c>changes-scheduled</c>: "Scheduled changes" (T-0235).</summary>
    public const string ChangesScheduled = "changes-scheduled";

    /// <summary><c>changes-unscheduled</c>: "Took the time off changes".</summary>
    public const string ChangesUnscheduled = "changes-unscheduled";

    /// <summary><c>status-published</c>: "Published".</summary>
    public const string StatusPublished = "status-published";

    /// <summary><c>status-draft</c>: "Made a draft".</summary>
    public const string StatusDraft = "status-draft";

    /// <summary><c>status-scheduled</c>: "Scheduled".</summary>
    public const string StatusScheduled = "status-scheduled";

    /// <summary><c>status-archived</c>: "Archived".</summary>
    public const string StatusArchived = "status-archived";

    /// <summary><c>publish-confirmed</c>: "Confirmed publishing".</summary>
    public const string PublishConfirmed = "publish-confirmed";

    /// <summary><c>publish-declined</c>: "Declined publishing".</summary>
    public const string PublishDeclined = "publish-declined";

    /// <summary><c>publish-not-asked</c>: "Couldn't ask before publishing".</summary>
    public const string PublishNotAsked = "publish-not-asked";

    /// <summary><c>content-deleted</c>: "Deleted for good".</summary>
    public const string ContentDeleted = "content-deleted";

    /// <summary><c>media-uploaded</c>: "Uploaded a file".</summary>
    public const string MediaUploaded = "media-uploaded";

    /// <summary><c>media-replaced</c>: "Replaced a file".</summary>
    public const string MediaReplaced = "media-replaced";

    /// <summary><c>media-deleted</c>: "Deleted a file".</summary>
    public const string MediaDeleted = "media-deleted";

    /// <summary><c>media-archived</c>: "Archived a file".</summary>
    public const string MediaArchived = "media-archived";

    /// <summary><c>media-unarchived</c>: "Brought back a file".</summary>
    public const string MediaUnarchived = "media-unarchived";

    /// <summary><c>media-described</c>: "Described an image".</summary>
    public const string MediaDescribed = "media-described";

    /// <summary><c>upload-address</c>: "Got an upload address".</summary>
    public const string UploadAddress = "upload-address";

    /// <summary><c>preview-link</c>: "Made a preview link".</summary>
    public const string PreviewLink = "preview-link";

    /// <summary><c>settings-changed</c>: "Changed the site settings".</summary>
    public const string SettingsChanged = "settings-changed";

    /// <summary><c>menu-changed</c>: "Changed the menu".</summary>
    public const string MenuChanged = "menu-changed";

    /// <summary><c>theme-changed</c>: "Changed the colour theme".</summary>
    public const string ThemeChanged = "theme-changed";

    /// <summary><c>tags-changed</c>: "Changed the tags".</summary>
    public const string TagsChanged = "tags-changed";

    /// <summary><c>tags-saved</c>: "Changed an item's tags".</summary>
    public const string TagsSaved = "tags-saved";

    /// <summary><c>profile-saved</c>: "Saved a profile".</summary>
    public const string ProfileSaved = "profile-saved";

    /// <summary><c>editor-added</c>: "Added an editor".</summary>
    public const string EditorAdded = "editor-added";

    /// <summary><c>editor-role-changed</c>: "Changed an editor's role".</summary>
    public const string EditorRoleChanged = "editor-role-changed";

    /// <summary><c>editor-removed</c>: "Removed an editor".</summary>
    public const string EditorRemoved = "editor-removed";

    /// <summary><c>editor-invited</c>: "Sent an invitation".</summary>
    public const string EditorInvited = "editor-invited";

    /// <summary><c>editor-invite-failed</c>: "Invitation not sent".</summary>
    public const string EditorInviteFailed = "editor-invite-failed";

    /// <summary><c>comment-approved</c>: "Approved a comment".</summary>
    public const string CommentApproved = "comment-approved";

    /// <summary><c>comment-rejected</c>: "Rejected a comment".</summary>
    public const string CommentRejected = "comment-rejected";

    /// <summary><c>comment-removed</c>: "Removed a comment".</summary>
    public const string CommentRemoved = "comment-removed";

    /// <summary><c>comment-deleted</c>: "Deleted a comment".</summary>
    public const string CommentDeleted = "comment-deleted";

    /// <summary><c>message-deleted</c>: "Deleted a message".</summary>
    public const string MessageDeleted = "message-deleted";

    /// <summary><c>messages-deleted-read</c>: "Deleted the read messages".</summary>
    public const string MessagesDeletedRead = "messages-deleted-read";

    /// <summary><c>backup-downloaded</c>: "Downloaded a backup".</summary>
    public const string BackupDownloaded = "backup-downloaded";

    /// <summary><c>backup-imported</c>: "Imported a backup".</summary>
    public const string BackupImported = "backup-imported";

    /// <summary><c>site-reset</c>: "Reset the site".</summary>
    public const string SiteReset = "site-reset";

    /// <summary><c>audit-exported</c>: "Downloaded the audit log".</summary>
    public const string AuditExported = "audit-exported";

    /// <summary><c>reindex-requested</c>: "Asked for a new search index".</summary>
    public const string ReindexRequested = "reindex-requested";

    /// <summary><c>oauth-grant</c>: "Connected an app".</summary>
    public const string OAuthGrant = "oauth-grant";

    /// <summary><c>oauth-denied</c>: "Refused an app".</summary>
    public const string OAuthDenied = "oauth-denied";

    /// <summary><c>oauth-revoke</c>: "Revoked an app".</summary>
    public const string OAuthRevoke = "oauth-revoke";

    /// <summary><c>oauth-grant-ended</c>: "An app's access ended".</summary>
    public const string OAuthGrantEnded = "oauth-grant-ended";

    /// <summary><c>oauth-code-reuse</c>: "Revoked an app: a sign-in code was used twice".</summary>
    public const string OAuthCodeReuse = "oauth-code-reuse";

    /// <summary><c>oauth-refresh-reuse</c>: "Revoked an app: an old token was used again".</summary>
    public const string OAuthRefreshReuse = "oauth-refresh-reuse";
}
