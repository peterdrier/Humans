using Humans.Base.Configuration;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Humans.Email.Services;

/// <summary>Connection and send only: no rendering, wrapping or metrics.</summary>
internal sealed class SmtpEmailTransport(IOptions<EmailSettings> settings, ILogger<SmtpEmailTransport> logger) : IEmailTransport
{
    private readonly EmailSettings _settings = settings.Value;

    internal Func<ISmtpClient> CreateClient { get; init; } = static () => new SmtpClient();

    public async Task SendAsync(
        string recipientEmail,
        string? recipientName,
        string subject,
        string htmlBody,
        string? plainTextBody,
        string? replyTo = null,
        IDictionary<string, string>? extraHeaders = null,
        CancellationToken cancellationToken = default,
        bool redact = false, string? templateName = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.SmtpHost))
                throw new InvalidOperationException("Email SMTP is not configured. Set Email:SmtpHost.");

            using var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.FromName, _settings.FromAddress));
            message.To.Add(recipientName is not null
                ? new MailboxAddress(recipientName, recipientEmail)
                : MailboxAddress.Parse(recipientEmail));
            message.Subject = subject;

            if (!string.IsNullOrEmpty(replyTo))
            {
                message.ReplyTo.Add(MailboxAddress.Parse(replyTo));
            }

            if (extraHeaders is not null)
            {
                foreach (var (name, value) in extraHeaders)
                {
                    message.Headers.Add(name, value);
                }
            }

            var bodyBuilder = new BodyBuilder
            {
                HtmlBody = htmlBody,
            };
            if (!string.IsNullOrEmpty(plainTextBody))
            {
                bodyBuilder.TextBody = plainTextBody;
            }
            message.Body = bodyBuilder.ToMessageBody();

            // Message-Id domain matches the From address, not the container hostname.
            var atIndex = _settings.FromAddress.IndexOf('@', StringComparison.Ordinal);
            var fromDomain = atIndex >= 0
                ? _settings.FromAddress[(atIndex + 1)..]
                : "nobodies.team";
            message.MessageId = $"{Guid.NewGuid()}@{fromDomain}";

            using var client = CreateClient();

            await client.ConnectAsync(
                _settings.SmtpHost,
                _settings.SmtpPort,
                _settings.UseSsl ? SecureSocketOptions.StartTls : SecureSocketOptions.None,
                cancellationToken);

            if (!string.IsNullOrEmpty(_settings.Username))
            {
                await client.AuthenticateAsync(_settings.Username, _settings.Password, cancellationToken);
            }

            await client.SendAsync(message, cancellationToken);
            try
            {
                await client.DisconnectAsync(true, cancellationToken);
            }
            catch (Exception ex)
            {
                // SMTP already accepted the message; a failed QUIT must not make the outbox resend it.
                if (redact)
                    logger.LogWarning("SMTP disconnect failed after accepting email {TemplateName}: {ExceptionType}",
                        templateName, ex.GetType().Name);
                else
                    logger.LogWarning(ex, "SMTP disconnect failed after accepting email to {Recipient}: {Subject}",
                        recipientEmail, subject);
            }

            if (redact)
                logger.LogInformation("Email sent: {TemplateName}", templateName);
            else
                logger.LogInformation("Email sent to {Recipient}: {Subject}", recipientEmail, subject);
        }
        catch (Exception ex)
        {
            if (redact)
                logger.LogError("Failed to send email {TemplateName}: {ExceptionType}", templateName, ex.GetType().Name);
            else
                logger.LogError(ex, "Failed to send email to {Recipient}: {Subject}", recipientEmail, subject);
            throw;
        }
    }
}
