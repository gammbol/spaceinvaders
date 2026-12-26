using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Tests;

// Синтетический сервер TLS на loopback, с собственным короткоживущим тестовым CA.
public static class SocketTests
{
    public static async Task RunAsync()
    {
        using RSA caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Orbital Duel Test CA", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var root = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(2));

        using RSA leafKey = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); san.AddIpAddress(IPAddress.Loopback);
        req.CertificateExtensions.Add(san.Build());
        using var publicLeaf = req.Create(root, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), RandomNumberGenerator.GetBytes(16));
        using var leaf = publicLeaf.CopyWithPrivateKey(leafKey);
        // Публичный CA сохраняем только во временный файл; системное доверие не меняем.
        string rootFile = Path.Combine(Path.GetTempPath(), "od-test-" + Guid.NewGuid().ToString("N") + ".cer");
        File.WriteAllBytes(rootFile, root.Export(X509ContentType.Cert));
        try
        {
            await TrustedCase(leaf, rootFile);
            await RejectedCase(leaf, new TlsSettings("wrong.invalid", rootFile));
            await RejectedCase(leaf, new TlsSettings("localhost"));  // CA не в системном хранилище
        }
        finally { File.Delete(rootFile); }
    }

    private static Socket Listener(out int port)
    {
        var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0)); listener.Listen(1);
        port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        return listener;
    }
    private static SslServerAuthenticationOptions ServerOptions(X509Certificate2 leaf) => new()
    {
        ServerCertificate = leaf, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
    };
    private static async Task TrustedCase(X509Certificate2 leaf, string rootFile)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        using var listener = Listener(out int port);
        using var client = new NetworkClient();
        Task work = client.Start("127.0.0.1", port, new TlsSettings("localhost", rootFile));
        using Socket peer = await listener.AcceptAsync(token);
        using var wire = new NetworkStream(peer, ownsSocket:false);
        using var tls = new SslStream(wire);
        await tls.AuthenticateAsServerAsync(ServerOptions(leaf), token);
        await tls.WriteAsync(Encoding.UTF8.GetBytes("{\"type\":\"hel"), token);
        await Task.Delay(20, token);
        await tls.WriteAsync(Encoding.UTF8.GetBytes("lo\",\"version\":2}\n{\"type\":\"rooms\",\"rooms\":[]}\n"), token);
        var seen = new List<string>();
        while (seen.Count < 3)
        {
            if (client.Events.TryDequeue(out var e)) seen.Add(e.Type);
            else await Task.Delay(5, token);
        }
        SelfTests.Check(seen.SequenceEqual(new[] { "connected", "hello", "rooms" }), "TLS + фрагментация");
        SelfTests.Check(client.Send(ClientMessages.Login("Alice","testPass123")) &&
            client.Send(ClientMessages.ListRooms()), "Очередь TLS-команд");
        byte[] buffer = new byte[128]; var framer = new LineBuffer(); var lines = new List<string>();
        while (lines.Count < 2)
        {
            int n = await tls.ReadAsync(buffer.AsMemory(), token);
            if (n == 0) throw new IOException("TLS закрылся до получения команд.");
            lines.AddRange(framer.Feed(buffer,n));
        }
        SelfTests.Check(lines[0].Contains("\"type\":\"login\"") &&
            lines[1] == "{\"type\":\"list_rooms\"}", "Порядок TLS-команд");
        tls.Close();
        peer.Close();
        await work.WaitAsync(token);
        SelfTests.Check(client.Events.TryDequeue(out var last) && last.Type == "disconnected", "Закрытие TLS");
    }
    private static async Task RejectedCase(X509Certificate2 leaf, TlsSettings settings)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        CancellationToken token = timeout.Token;
        using var listener = Listener(out int port);
        using var client = new NetworkClient();
        Task work = client.Start("127.0.0.1", port, settings);
        using Socket peer = await listener.AcceptAsync(token);
        using var wire = new NetworkStream(peer, ownsSocket:false);
        using var tls = new SslStream(wire);
        try { await tls.AuthenticateAsServerAsync(ServerOptions(leaf), token); }
        catch (Exception ex) when (ex is AuthenticationException or IOException) { }
        await work.WaitAsync(token);
        var events = new List<NetworkEvent>();
        while (client.Events.TryDequeue(out var e)) events.Add(e);
        SelfTests.Check(events.Count == 1 && events[0].Type == "disconnected", "TLS отвергает неверное имя / недоверенную цепочку");
    }
}
