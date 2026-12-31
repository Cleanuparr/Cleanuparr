using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Cleanuparr.Domain.Enums;
using Cleanuparr.Infrastructure.Features.Notifications.Email;
using Cleanuparr.Infrastructure.Services;
using Cleanuparr.Infrastructure.Tests.Features.Jobs.TestHelpers;
using Cleanuparr.Infrastructure.Tests.TestHelpers;
using Cleanuparr.Persistence;
using Cleanuparr.Persistence.Models.Configuration.General;
using Cleanuparr.Persistence.Models.Configuration.Notification;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Shouldly;
using Xunit;

namespace Cleanuparr.Infrastructure.Tests.Features.Notifications.Email;

public class EmailProxyTests
{
    private static EmailPayload CreatePayload() => new()
    {
        Subject = "Strike received",
        TextBody = "plain body",
        HtmlBody = "<p>html body</p>"
    };

    private static EmailConfig CreateConfig(string from, params string[] to) => new()
    {
        Host = "smtp.example.com",
        From = from,
        To = [.. to]
    };

    [Fact]
    public void BuildMessage_ParsesFromAndRecipients()
    {
        EmailConfig config = CreateConfig("Cleanuparr <cleanuparr@example.com>", "admin@example.com", "Ops <ops@example.com>");

        MimeMessage message = EmailProxy.BuildMessage(CreatePayload(), config);

        message.From.Mailboxes.Single().Name.ShouldBe("Cleanuparr");
        message.From.Mailboxes.Single().Address.ShouldBe("cleanuparr@example.com");
        message.To.Mailboxes.Select(mailbox => mailbox.Address).ShouldBe(["admin@example.com", "ops@example.com"]);
        message.Subject.ShouldBe("Strike received");
    }

    [Fact]
    public void BuildMessage_BuildsMultipartAlternativeWithBothParts()
    {
        MimeMessage message = EmailProxy.BuildMessage(CreatePayload(), CreateConfig("cleanuparr@example.com", "admin@example.com"));

        Multipart body = message.Body.ShouldBeAssignableTo<Multipart>()!;
        body.ContentType.MimeType.ShouldBe("multipart/alternative");
        message.TextBody.ShouldBe("plain body");
        message.HtmlBody.ShouldBe("<p>html body</p>");
    }

    [Fact]
    public void BuildMessage_WithInvalidAddress_Throws()
    {
        Should.Throw<ParseException>(() =>
            EmailProxy.BuildMessage(CreatePayload(), CreateConfig("cleanuparr@example.com", "not an address")));
    }

    [Theory]
    [InlineData(EmailEncryption.Preferred, 465, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Preferred, 587, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Preferred, 25, SecureSocketOptions.Auto)]
    [InlineData(EmailEncryption.Always, 465, SecureSocketOptions.SslOnConnect)]
    [InlineData(EmailEncryption.Always, 587, SecureSocketOptions.StartTls)]
    [InlineData(EmailEncryption.Always, 25, SecureSocketOptions.StartTls)]
    [InlineData(EmailEncryption.Never, 465, SecureSocketOptions.None)]
    [InlineData(EmailEncryption.Never, 587, SecureSocketOptions.None)]
    [InlineData(EmailEncryption.Never, 25, SecureSocketOptions.None)]
    public void MapEncryption_FollowsTheSonarrMapping(EmailEncryption encryption, int port, SecureSocketOptions expected)
    {
        EmailProxy.MapEncryption(encryption, port).ShouldBe(expected);
    }

    [Fact]
    public void MapEncryption_UndefinedValue_Throws()
    {
        Should.Throw<ArgumentOutOfRangeException>(() => EmailProxy.MapEncryption((EmailEncryption)99, 587));
    }

    [Fact]
    public async Task SendNotification_ConcurrentSends_EachResolvesItsOwnDataContext()
    {
        using DataContext seed = TestDataContextFactory.Create();
        DbContextOptions<DataContext> options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .Options;

        int contextsCreated = 0;
        ServiceCollection services = new();
        services.AddScoped(_ =>
        {
            Interlocked.Increment(ref contextsCreated);
            return new DataContext(options);
        });
        await using ServiceProvider provider = services.BuildServiceProvider();

        EmailProxy proxy = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new CertificateValidationService(NullLogger<CertificateValidationService>.Instance),
            NullLogger<EmailProxy>.Instance);
        EmailConfig config = new()
        {
            Host = "127.0.0.1",
            Port = 1,
            From = "cleanuparr@example.com",
            To = ["admin@example.com"]
        };

        Task first = proxy.SendNotification(CreatePayload(), config);
        Task second = proxy.SendNotification(CreatePayload(), config);

        await Should.ThrowAsync<EmailException>(first);
        await Should.ThrowAsync<EmailException>(second);
        contextsCreated.ShouldBe(2);
    }

    [Fact]
    public async Task SendNotification_ConfiguredStartTlsWithoutServerSupport_Throws()
    {
        using TestSmtpServer server = new(supportStartTls: false, advertiseAuth: false);
        EmailConfig config = new()
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Encryption = EmailEncryption.Always,
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        };
        config.Validate();

        using DataContext seed = TestDataContextFactory.Create();
        (EmailProxy proxy, ServiceProvider provider) = CreateProxy(seed);
        await using (provider)
        {
            await Should.ThrowAsync<NotSupportedException>(() => proxy.SendNotification(CreatePayload(), config));
        }
    }

    [Fact]
    public async Task SendNotification_WithUsername_AuthenticatesBeforeSending()
    {
        using TestSmtpServer server = new(supportStartTls: false, advertiseAuth: true);
        EmailConfig config = new()
        {
            Host = "127.0.0.1",
            Port = server.Port,
            Encryption = EmailEncryption.Never,
            Username = "user",
            Password = "secret",
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        };
        config.Validate();

        using DataContext seed = TestDataContextFactory.Create();
        (EmailProxy proxy, ServiceProvider provider) = CreateProxy(seed);
        await using (provider)
        {
            await proxy.SendNotification(CreatePayload(), config);
        }

        server.SawAuth.ShouldBeTrue();
    }

    [Fact]
    public async Task SendNotification_WithUntrustedCertificate_Throws()
    {
        using TestSmtpServer server = new(supportStartTls: true, advertiseAuth: false, CreateSelfSignedCertificate());
        EmailConfig config = new()
        {
            Host = "127.1",
            Port = server.Port,
            Encryption = EmailEncryption.Always,
            From = "cleanuparr@example.com",
            To = ["admin@example.com"],
        };
        config.Validate();

        using DataContext seed = TestDataContextFactory.Create();
        GeneralConfig general = await seed.GeneralConfigs.FirstAsync();
        general.HttpCertificateValidation = CertificateValidationType.Enabled;
        await seed.SaveChangesAsync();
        (EmailProxy proxy, ServiceProvider provider) = CreateProxy(seed);
        await using (provider)
        {
            EmailException exception = await Should.ThrowAsync<EmailException>(() => proxy.SendNotification(CreatePayload(), config));
            exception.InnerException.ShouldBeOfType<SslHandshakeException>();
        }
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new("CN=cleanuparr-test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pfx), password: null);
    }

    private static (EmailProxy Proxy, ServiceProvider Provider) CreateProxy(DataContext seed)
    {
        DbContextOptions<DataContext> options = new DbContextOptionsBuilder<DataContext>()
            .UseSqlite(seed.Database.GetDbConnection())
            .Options;
        ServiceCollection services = new();
        services.AddScoped(_ => new DataContext(options));
        ServiceProvider provider = services.BuildServiceProvider();
        EmailProxy proxy = new(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new CertificateValidationService(NullLogger<CertificateValidationService>.Instance),
            NullLogger<EmailProxy>.Instance);
        return (proxy, provider);
    }
}
