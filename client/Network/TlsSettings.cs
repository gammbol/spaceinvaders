using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SpaceInvadersClient.Network;

// Проверку имени и цепочки выполняет SslStream. Ни одного callback, разрешающего любые сертификаты.
public sealed record TlsSettings(string ServerName, string? TrustedCertificatePath = null)
{
    internal X509Certificate2? LoadTrust()
    {
        if (string.IsNullOrWhiteSpace(TrustedCertificatePath)) return null;
        string path = TrustedCertificatePath;
        string content = File.ReadAllText(path);
        if (content.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
            throw new InvalidDataException("Выберите только публичный сертификат, без приватного ключа.");
        X509Certificate2 cert = content.Contains("-----BEGIN CERTIFICATE-----",
            StringComparison.Ordinal) ? X509Certificate2.CreateFromPem(content) : new X509Certificate2(path);
        if (cert.HasPrivateKey)
        {
            cert.Dispose();
            throw new InvalidDataException("Выберите публичный сертификат, не файл с закрытым ключом.");
        }
        return cert;
    }

    internal SslClientAuthenticationOptions CreateOptions(X509Certificate2? trusted)
    {
        if (string.IsNullOrWhiteSpace(ServerName))
            throw new ArgumentException("Введите имя сервера из сертификата.");
        var options = new SslClientAuthenticationOptions
        {
            TargetHost = ServerName,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            CertificateRevocationCheckMode = X509RevocationMode.Online
        };
        if (trusted != null)
        {
            // Отдельное локальное доверие, только для этого соединения.
            // У автономного учебного CA / самоподписанного сертификата нет CRL.
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck,
                VerificationFlags = X509VerificationFlags.NoFlag
            };
            policy.CustomTrustStore.Add(trusted);
            policy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // serverAuth
            options.CertificateChainPolicy = policy;
        }
        return options;
    }
}
