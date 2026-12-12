using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Ecosys.Finance.Infrastructure.Services.Messaging;

public sealed record OutgoingAttachment(string FileName, string ContentType, byte[] Content);

public sealed record OutgoingEmail(string To, string FromName, string Subject, string Body, IReadOnlyList<OutgoingAttachment> Attachments);

/// <summary>Hands a message to a mail server. Throws on failure; the outbox retries.</summary>
public interface IEmailSender
{
    Task SendAsync(OutgoingEmail email, CancellationToken ct);
}

public sealed class EmailOptions
{
    public const string Section = "Email";

    /// <summary>Envelope sender, for example "finance@ecosys.example". Replies go here unless ReplyTo is set.</summary>
    public string From { get; set; } = "no-reply@ecosys.local";

    public string? ReplyTo { get; set; }
    public SmtpOptions Smtp { get; set; } = new();

    public sealed class SmtpOptions
    {
        /// <summary>When empty, mail is written to the log instead of sent (development).</summary>
        public string? Host { get; set; }

        public int Port { get; set; } = 587;
        public string? UserName { get; set; }
        public string? Password { get; set; }

        /// <summary>StartTls on 587 (default), SslOnConnect on 465.</summary>
        public SecureSocketOptions Security { get; set; } = SecureSocketOptions.StartTls;
    }
}

/// <summary>Development sender: logs what would be sent.</summary>
public sealed class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        logger.LogInformation("Email to {To}: {Subject} ({Attachments} attachments)", email.To, email.Subject, email.Attachments.Count);
        return Task.CompletedTask;
    }
}

/// <summary>SMTP through MailKit, with STARTTLS or implicit TLS.</summary>
public sealed class SmtpEmailSender(IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(OutgoingEmail email, CancellationToken ct)
    {
        var o = options.Value;
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(email.FromName, o.From));
        if (!string.IsNullOrWhiteSpace(o.ReplyTo)) message.ReplyTo.Add(MailboxAddress.Parse(o.ReplyTo));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.Subject = email.Subject;
        var body = new BodyBuilder { TextBody = email.Body };
        foreach (var a in email.Attachments)
            body.Attachments.Add(a.FileName, a.Content, ContentType.Parse(a.ContentType));
        message.Body = body.ToMessageBody();

        var host = o.Smtp.Host ?? throw new InvalidOperationException("Email:Smtp:Host is not set.");
        using var client = new SmtpClient();
        await client.ConnectAsync(host, o.Smtp.Port, o.Smtp.Security, ct);
        if (!string.IsNullOrEmpty(o.Smtp.UserName))
            await client.AuthenticateAsync(o.Smtp.UserName, o.Smtp.Password ?? "", ct);
        await client.SendAsync(new SendRequest(message), ct);
        await client.DisconnectAsync(true, ct);
    }
}

/// <summary>Renders a document attached to an email (an invoice or statement PDF) at the moment it is sent.</summary>
public interface IEmailAttachmentRenderer
{
    string Kind { get; }

    Task<OutgoingAttachment> RenderAsync(Guid companyId, Domain.Messaging.EmailAttachment attachment, CancellationToken ct);
}
