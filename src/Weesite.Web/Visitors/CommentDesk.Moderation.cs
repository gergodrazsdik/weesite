using System.Security.Claims;
using Weesite.Content;
using Weesite.Web.Admin;

namespace Weesite.Web.Visitors;

/// <summary>What became of a moderation.</summary>
internal enum ModerationOutcome
{
    /// <summary>Done.</summary>
    Done,

    /// <summary>No such comment.</summary>
    NotFound,

    /// <summary>The editor may not moderate the comments of that post.</summary>
    Forbidden,

    /// <summary>Nothing waits: a published comment without an edit, or a rejected one.</summary>
    NothingWaiting,

    /// <summary>
    /// The comment changed since the moderator read it (F-0209): its writer edited or deleted it, or
    /// another moderator decided first. Nothing was done; read it again.
    /// </summary>
    Changed,

    /// <summary>Only admins may remove a published comment (T-0180), or approve a removed one again (Q-0017).</summary>
    AdminsOnly,

    /// <summary>There's nothing published to remove: it waits, or it's rejected, deleted or removed already.</summary>
    NotPublished,

    /// <summary>
    /// A removed comment whose name and text the clean-up cleared, <see cref="CommentCleanUp.RejectedDays"/>
    /// days after its removal: there's nothing left to approve (F-0333).
    /// </summary>
    TextCleared,
}

// Moderation: what editors do with comments. Admins moderate every post's comments, authors
// their own posts'.
internal sealed partial class CommentDesk
{
    /// <summary>Gets whether an editor may moderate the comments of a post: admins every post's, authors their own.</summary>
    /// <param name="user">The editor.</param>
    /// <param name="post">The post's source path.</param>
    /// <returns>True when they may.</returns>
    public bool CanModerate(ClaimsPrincipal user, string post)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.IsInRole(nameof(EditorRole.Admin)) || CanModerate(user, FindPost(post));
    }

    /// <summary>Lists the comments an editor may moderate, oldest first.</summary>
    /// <param name="user">The editor.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The comments.</returns>
    public async Task<IReadOnlyList<Comment>> ListAsync(ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var all = await store.ListAsync(cancellationToken);
        var posts = Posts();
        return [.. all.Where(c => CanModerate(user, posts.GetValueOrDefault(c.Post)))];
    }

    /// <summary>
    /// Counts the comments waiting for an editor, from the catalog's last load rather than the store,
    /// so every admin page can show it (F-0225). It can lag another replica's change by the reload
    /// interval; this replica's own changes count at once.
    /// </summary>
    /// <param name="user">The editor.</param>
    /// <returns>How many wait on the posts they may moderate.</returns>
    public int WaitingCount(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var posts = Posts();
        return catalog.Waiting.Where(pair => CanModerate(user, posts.GetValueOrDefault(pair.Key))).Sum(pair => pair.Value);
    }

    /// <summary>Gets every post, published or not, by its source path: one lookup for a list of comments (F-0225).</summary>
    /// <returns>The posts.</returns>
    public IReadOnlyDictionary<string, ContentItem> Posts()
    {
        var catalogNow = content.Current;
        return catalogNow.Posts.Concat(catalogNow.Unpublished)
            .Where(i => i.Kind == ContentKind.Post)
            .GroupBy(i => i.SourcePath, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    /// <summary>Finds a post, published or not, by its source path.</summary>
    /// <param name="post">The source path.</param>
    /// <returns>The post, or null when it's gone.</returns>
    public ContentItem? FindPost(string post)
    {
        var catalogNow = content.Current;
        return catalogNow.Posts.Concat(catalogNow.Unpublished).FirstOrDefault(i => i.Kind == ContentKind.Post && string.Equals(i.SourcePath, post, StringComparison.Ordinal));
    }

    /// <summary>
    /// Approves a comment, or the edit waiting beside it, as the moderator read it (F-0209): with the
    /// <see cref="Comment.Stamp"/> they read, and refused as <see cref="ModerationOutcome.Changed"/>
    /// when its text changed since, or when there's no stamp, so what's published is what they saw.
    /// </summary>
    /// <param name="user">The editor.</param>
    /// <param name="post">The post's source path.</param>
    /// <param name="id">The comment's ID.</param>
    /// <param name="seen">The stamp of the comment as the moderator read it.</param>
    /// <param name="via">What the audit entry adds, such as the app that did it.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>What became of it.</returns>
    public async Task<ModerationOutcome> ApproveAsync(ClaimsPrincipal user, string post, string id, string? seen, string? via, CancellationToken cancellationToken)
    {
        var cleared = false;
        var adminsOnly = false;
        var admin = user.IsInRole(nameof(EditorRole.Admin));
        var outcome = await ModerateAsync(user, post, id, AuditActions.CommentApproved, via, seen ?? "", c =>
        {
            cleared = c.Status == CommentStatus.Removed && c.Text.Length == 0;
            // Only admins remove a published comment, so only they take a removal back (Q-0017).
            adminsOnly = c.Status == CommentStatus.Removed && !admin;
            return c.Status switch
            {
                // A rejected one too, until the clean-up deletes it: a rejection can be taken back
                // (U-49). A removed one too, until the clean-up clears its text (Q-0017, F-0333): it's
                // back on its post, in its marker's place, and its writer can edit or delete it again.
                CommentStatus.Pending or CommentStatus.Rejected => c with { Status = CommentStatus.Approved },
                CommentStatus.Removed when c.Text.Length > 0 && admin => c with { Status = CommentStatus.Approved },
                CommentStatus.Approved when c.PendingText is { } edit => c with { Text = edit, PendingText = null, Revised = time.GetUtcNow() },
                _ => null,
            };
        }, cancellationToken);
        return outcome != ModerationOutcome.NothingWaiting ? outcome
            : adminsOnly ? ModerationOutcome.AdminsOnly
            : cleared ? ModerationOutcome.TextCleared
            : outcome;
    }

    /// <summary>
    /// Rejects a comment that waits, or the edit waiting beside a published one (the published text
    /// stays). A published comment without an edit has nothing waiting: <see cref="RemoveAsync"/>
    /// takes one off its post (F-0210).
    /// </summary>
    /// <param name="user">The editor.</param>
    /// <param name="post">The post's source path.</param>
    /// <param name="id">The comment's ID.</param>
    /// <param name="seen">The stamp of the comment as the moderator read it, when they send one: then a comment changed since is left alone.</param>
    /// <param name="via">What the audit entry adds.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>What became of it.</returns>
    public Task<ModerationOutcome> RejectAsync(ClaimsPrincipal user, string post, string id, string? seen, string? via, CancellationToken cancellationToken) =>
        ModerateAsync(user, post, id, AuditActions.CommentRejected, via, seen, c => c.Status switch
        {
            CommentStatus.Pending => c with { Status = CommentStatus.Rejected },
            CommentStatus.Approved when c.PendingText is not null => c with { PendingText = null },
            _ => null,
        }, cancellationToken);

    /// <summary>
    /// Takes a published comment off its post, with an edit waiting beside it or not: its place stays
    /// marked as removed by a moderator (T-0161, T-0180, F-0210). Admins only.
    /// </summary>
    /// <param name="user">The admin.</param>
    /// <param name="post">The post's source path.</param>
    /// <param name="id">The comment's ID.</param>
    /// <param name="seen">The stamp of the comment as the admin read it, when they send one.</param>
    /// <param name="via">What the audit entry adds.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>What became of it.</returns>
    public async Task<ModerationOutcome> RemoveAsync(ClaimsPrincipal user, string post, string id, string? seen, string? via, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        var outcome = await ModerateAsync(user, post, id, AuditActions.CommentRemoved, via, seen, c =>
            !user.IsInRole(nameof(EditorRole.Admin)) || c.Status != CommentStatus.Approved ? null : c with { Status = CommentStatus.Removed, PendingText = null }, cancellationToken);
        return outcome != ModerationOutcome.NothingWaiting ? outcome
            : user.IsInRole(nameof(EditorRole.Admin)) ? ModerationOutcome.NotPublished
            : ModerationOutcome.AdminsOnly;
    }

    /// <summary>The comments of a post waiting for a moderator, oldest first (T-0161).</summary>
    /// <param name="user">The moderator.</param>
    /// <param name="post">The post.</param>
    /// <param name="cancellationToken">Stops the read.</param>
    /// <returns>The comments, or empty when the user can't moderate this post.</returns>
    public async Task<IReadOnlyList<Comment>> WaitingOnAsync(ClaimsPrincipal user, ContentItem post, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(post);
        if (Signed(user) is null || !CanModerate(user, post.SourcePath))
        {
            return [];
        }

        var all = await store.ListAsync(cancellationToken);
        return [.. all.Where(c => c.Post == post.SourcePath && c.Waiting).OrderBy(c => c.Id, StringComparer.Ordinal)];
    }

    /// <summary>Deletes a comment.</summary>
    /// <param name="user">The editor.</param>
    /// <param name="post">The post's source path.</param>
    /// <param name="id">The comment's ID.</param>
    /// <param name="via">What the audit entry adds.</param>
    /// <param name="cancellationToken">Stops it.</param>
    /// <returns>What became of it.</returns>
    public async Task<ModerationOutcome> DeleteAsync(ClaimsPrincipal user, string post, string id, string? via, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (await store.GetAsync(post ?? "", id ?? "", cancellationToken) is not { } comment)
        {
            return ModerationOutcome.NotFound;
        }

        if (!CanModerate(user, comment.Post))
        {
            return ModerationOutcome.Forbidden;
        }

        await store.DeleteAsync(comment.Post, comment.Id, cancellationToken);
        await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(user), AuditActions.CommentDeleted, Target(comment, via)), CancellationToken.None);
        await catalog.RefreshAsync(cancellationToken);
        return ModerationOutcome.Done;
    }

    private static string Target(Comment comment, string? via) =>
        via is null ? $"{comment.Post}#{comment.Id}" : $"{comment.Post}#{comment.Id} ({via})";

    private static bool CanModerate(ClaimsPrincipal user, ContentItem? item) =>
        user.IsInRole(nameof(EditorRole.Admin))
        || (user.IsInRole(nameof(EditorRole.Author)) && item is not null
            && EditorRights.AuthorId(user) is { } author && string.Equals(item.AuthorId, author, StringComparison.Ordinal));

    // Reads the comment, decides on it as read, and saves at that version (F-0209). When it changed
    // meanwhile, it's read and decided again, unless the moderator sent the stamp they read: then
    // their decision was about something else, and it's left to them.
    private async Task<ModerationOutcome> ModerateAsync(ClaimsPrincipal user, string post, string id, string action, string? via, string? seen, Func<Comment, Comment?> change, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);
        for (var attempt = 0; attempt < Attempts; attempt++)
        {
            if (await store.GetAsync(post ?? "", id ?? "", cancellationToken) is not { } comment)
            {
                return ModerationOutcome.NotFound;
            }

            if (!CanModerate(user, comment.Post))
            {
                return ModerationOutcome.Forbidden;
            }

            if (seen is not null && !string.Equals(seen, comment.Stamp, StringComparison.Ordinal))
            {
                return ModerationOutcome.Changed;
            }

            if (change(comment) is not { } changed)
            {
                return ModerationOutcome.NothingWaiting;
            }

            if (await store.SaveAsync(changed with { Moderated = time.GetUtcNow() }, cancellationToken) is not null)
            {
                await audit.WriteAsync(new AuditEntry(time.GetUtcNow(), EditorClaims.Email(user), action, Target(comment, via)), CancellationToken.None);
                await catalog.RefreshAsync(cancellationToken);
                return ModerationOutcome.Done;
            }
        }

        return ModerationOutcome.Changed;
    }
}
