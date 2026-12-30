using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Cleanuparr.Infrastructure.Tests.TestHelpers;

public static class SmtpTlsServerFactory
{
    public static (int Port, IDisposable Server) StartTlsServer()
    {
        try
        {
            X509Certificate2 certificate = CreateSelfSignedCertificate();
            TestSmtpServer server = new(
                supportStartTls: true,
                advertiseAuth: false,
                certificate: certificate);
            return (server.Port, server);
        }
        catch (Exception exception) when (
            exception is CryptographicException
                or PlatformNotSupportedException
                or IOException)
        {
            OpenSslSmtpServer server = new();
            return (server.Port, server);
        }
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest request = new(
            "CN=cleanuparr-test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1));
        byte[] pfx = certificate.Export(X509ContentType.Pfx);
        return X509CertificateLoader.LoadPkcs12(pfx, password: null, X509KeyStorageFlags.EphemeralKeySet);
    }
}
