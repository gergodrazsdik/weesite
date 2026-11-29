using Weesite.Web.Email;

namespace Weesite.Web.Tests;

/// <summary>Records what it sends, or fails like a server that can't be reached (T-0216: one copy).</summary>
/// <param name="fail">Whether it fails from the start.</param>
internal sealed class RecordingSender(bool fail = false) : IEmailSender
{
    /// <summary>Gets what was sent.</summary>
    public List<EmailMessage> Sent { get; } = [];

    /// <summary>Gets or sets whether sending fails.</summary>
    public bool Fail { get; set; } = fail;

    /// <inheritdoc />
    public bool IsConfigured => true;

    /// <inheritdoc />
    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        if (Fail)
        {
            throw new IOException("The server refused the connection.");
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }
}
