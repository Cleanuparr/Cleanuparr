using System.Net.Sockets;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Cleanuparr.Infrastructure.Features.Notifications.Email;

public sealed class EmailProxy : IEmailProxy
{
    private const int SslPort = 465;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly CertificateValidationService _certificateValidationService;
    private readonly ILogger<EmailProxy> _logger;

    public EmailProxy(
        IServiceScopeFactory scopeFactory,
        CertificateValidationService certificateValidationService,
        ILogger<EmailProxy> logger)
    {
        _scopeFactory = scopeFactory;
        _certificateValidationService = certificateValidationService;
        _logger = logger;
    }

    public async Task SendNotification(EmailPayload payload, EmailConfig config)
    {
        GeneralConfig general;
        await using (AsyncServiceScope scope = _scopeFactory.CreateAsyncScope())
        {
            DataContext dataContext = scope.ServiceProvider.GetRequiredService<DataContext>();
            general = await dataContext.GeneralConfigs.AsNoTracking().FirstAsync();
        }

        using SmtpClient client = new();
        client.Timeout = general.HttpTimeout * 1000;
        client.ServerCertificateValidationCallback = (sender, certificate, chain, errors) =>
            _certificateValidationService.ShouldByPassValidationError(general.HttpCertificateValidation, sender, certificate, chain, errors);

        try
        {
            MimeMessage message = BuildMessage(payload, config);

            _logger.LogTrace("sending notification to Email: {Host}:{Port}", config.Host, config.Port);

            await client.ConnectAsync(config.Host, config.Port, MapEncryption(config.Encryption, config.Port));

            if (!string.IsNullOrWhiteSpace(config.Username))
            {
                await client.AuthenticateAsync(config.Username, config.Password ?? string.Empty);
            }

            await client.SendAsync(message);
            await client.DisconnectAsync(true);
        }
        catch (ParseException exception)
        {
            throw new EmailException($"Unable to send notification | invalid email address: {exception.Message}", exception);
        }
        catch (SmtpCommandException exception)
        {
            throw new EmailException($"Unable to send notification | the SMTP server rejected the request: {exception.Message}", exception);
        }
        catch (SmtpProtocolException exception)
        {
            throw new EmailException("Unable to send notification | the SMTP server sent an unexpected response, check the port and encryption", exception);
        }
        catch (AuthenticationException exception)
        {
            throw new EmailException("Unable to send notification | the SMTP server rejected the credentials", exception);
        }
        catch (SslHandshakeException exception)
        {
            throw new EmailException("Unable to send notification | TLS handshake failed, check the encryption setting and the server certificate", exception);
        }
        catch (SocketException exception)
        {
            throw new EmailException($"Unable to send notification | cannot reach {config.Host}:{config.Port}", exception);
        }
        catch (IOException exception)
        {
            throw new EmailException("Unable to send notification | the connection to the SMTP server was lost", exception);
        }
        catch (OperationCanceledException exception)
        {
            throw new EmailException("Unable to send notification | the SMTP server timed out", exception);
        }
    }

    internal static MimeMessage BuildMessage(EmailPayload payload, EmailConfig config)
    {
        MimeMessage message = new();
        message.From.Add(MailboxAddress.Parse(config.From.Trim()));

        foreach (string recipient in config.To)
        {
            message.To.Add(MailboxAddress.Parse(recipient.Trim()));
        }

        message.Subject = payload.Subject;

        BodyBuilder body = new()
        {
            TextBody = payload.TextBody,
            HtmlBody = payload.HtmlBody
        };
        message.Body = body.ToMessageBody();

        return message;
    }

    internal static SecureSocketOptions MapEncryption(EmailEncryption encryption, int port)
    {
        return encryption switch
        {
            EmailEncryption.Preferred => SecureSocketOptions.Auto,
            EmailEncryption.Always => port == SslPort ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
            EmailEncryption.Never => SecureSocketOptions.None,
            _ => throw new ArgumentOutOfRangeException(nameof(encryption), encryption, null)
        };
    }
}
