using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Weesite.Web.Admin;
using Weesite.Web.Email;
using Weesite.Web.Visitors;

namespace Weesite.Web.Tests;

/// <summary>
/// SMTP settings that can't be read (F-0313): mail isn't set up, the log says why once, and
/// nothing else stops. They used to throw on every read, so the digests' background service
/// faulted and the host stopped, public site included, on every replica.
/// </summary>
internal sealed class UnreadableSmtpTests
{
    private const string Unreadable = "Weesite.Web.Email.ConfiguredEmailSender Error: Mail isn't sent: the SMTP settings can't be read.";

    [Test]
    public async Task An_unreadable_setting_is_mail_not_set_up_and_the_app_keeps_serving()
    {
        using var log = new LogLines();
        await using var root = new SiteFactory();
        await using var site = root.WithWebHostBuilder(b => b
            .UseSetting("Email:Smtp:Host", "smtp.example.com")
            .UseSetting("Email:From", "Example Site <noreply@example.com>")
            .ConfigureLogging(l => l.AddProvider(log)));
        using var client = site.CreateClient();
        var digests = site.Services.GetServices<IHostedService>().OfType<DigestSender>().Single();

        // The digests look at once when the app starts, and read the settings then.
        await Eventually.TrueAsync(() => Count(log) == 1, "the error about the SMTP settings");
        var sent = await digests.RunOnceAsync(CancellationToken.None);
        await digests.RunOnceAsync(CancellationToken.None);
        using var home = await client.GetAsync(new Uri("/", UriKind.Relative));

        await Assert.That(sent).IsEqualTo(0);
        await Assert.That(home.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(site.Services.GetRequiredService<EditorInvitations>().IsSending).IsFalse();
        await Assert.That(digests.ExecuteTask!.IsCompleted).IsFalse();
        await Assert.That(Count(log)).IsEqualTo(1);
        await Assert.That(log.Lines.Single(l => l.StartsWith(Unreadable, StringComparison.Ordinal))).Contains("Email:From must be a plain address");

        // Another value that can't be read is said once more; settings that can be read set mail up.
        var configuration = site.Services.GetRequiredService<IConfiguration>();
        configuration["Email:From"] = "noreply@example.com";
        configuration["Email:Smtp:Security"] = "starttls";
        var sender = site.Services.GetRequiredService<IEmailSender>();
        await Assert.That(sender.IsConfigured).IsFalse();
        await Assert.That(sender.IsConfigured).IsFalse();
        await Assert.That(Count(log)).IsEqualTo(2);

        configuration["Email:Smtp:Security"] = "StartTls";
        await Assert.That(sender.IsConfigured).IsTrue();
        await Assert.That(Count(log)).IsEqualTo(2);
    }

    private static int Count(LogLines log) => log.Lines.Count(l => l.StartsWith(Unreadable, StringComparison.Ordinal));
}
