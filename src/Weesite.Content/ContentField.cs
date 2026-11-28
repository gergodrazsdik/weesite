namespace Weesite.Content;

/// <summary>
/// The field of a post or page a problem is about (T-0209), so the editor can mark it and link to
/// it: given where the problem is found (the parser, the save's checks, the editor's form) rather
/// than guessed from the message's words.
/// </summary>
public enum ContentField
{
    /// <summary>No one field: the file as a whole, or something else.</summary>
    None,

    /// <summary>The title.</summary>
    Title,

    /// <summary>The summary.</summary>
    Summary,

    /// <summary>The slug.</summary>
    Slug,

    /// <summary>The date.</summary>
    Date,

    /// <summary>The update date.</summary>
    Updated,

    /// <summary>The publish time of a scheduled item.</summary>
    PublishAt,

    /// <summary>The language.</summary>
    Language,

    /// <summary>The tags.</summary>
    Tags,

    /// <summary>The text.</summary>
    Body,

    /// <summary>The kind: post or page.</summary>
    Kind,

    /// <summary>The status.</summary>
    Status,

    /// <summary>The earlier addresses (redirect_from).</summary>
    RedirectFrom,
}
