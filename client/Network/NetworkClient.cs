using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

namespace SpaceInvadersClient.Network;

// TCP-сокет + SslStream; TLS завершается до чтения hello или отправки пароля.
public sealed class NetworkClient : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<byte[]> outgoing = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true });
    private Socket? socket;
    private readonly object udpLock = new();
    private UdpTransport? udp;
    private IPEndPoint? local, remote;
    private int started;
    public ConcurrentQueue<NetworkEvent> Events { get; } = new();

    public Task Start(string host, int port, TlsSettings settings)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("Соединение уже запущено.");
        return Task.Run(() => ConnectTls(host, port, settings));
    }

    private async Task ConnectTls(string host, int port, TlsSettings settings)
    {
        string reason = "Соединение закрыто.";
        Task? sender = null, receiver = null;
        try
        {
            using Socket active = new(AddressFamily.InterNetwork,
                SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            socket = active;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await active.ConnectAsync(host, port, timeout.Token);
            local = (IPEndPoint)active.LocalEndPoint!;
            remote = (IPEndPoint)active.RemoteEndPoint!;
            using var wire = new NetworkStream(active, ownsSocket: false);
            using var tls = new SslStream(wire, leaveInnerStreamOpen: false);
            using var trusted = settings.LoadTrust();
            await tls.AuthenticateAsClientAsync(settings.CreateOptions(trusted), timeout.Token);
            timeout.CancelAfter(Timeout.InfiniteTimeSpan);
            if (!tls.IsAuthenticated || !tls.IsEncrypted)
                throw new AuthenticationException("TLS не установлен.");
            Events.Enqueue(new NetworkEvent("connected", default));
            sender = SendLoopAsync(tls, cancellation.Token);
            receiver = ReceiveLoopAsync(tls, cancellation.Token);
            await await Task.WhenAny(sender, receiver);
            reason = "Сервер закрыл соединение.";
        }
        catch (AuthenticationException)
        {
            reason = "TLS: сертификат не прошёл проверку или не совпадает имя сервера. Проверьте доверенный сертификат и TLS-имя.";
        }
        catch (OperationCanceledException)
        {
            reason = cancellation.IsCancellationRequested
                ? "Соединение закрыто." : "Истекло время подключения/TLS.";
        }
        catch (Exception ex) { reason = "Ошибка соединения: " + ex.Message; }
        finally
        {
            cancellation.Cancel();
            outgoing.Writer.TryComplete();
            StopUdp();
            try { socket?.Dispose(); } catch { }
            foreach (Task? task in new[] { sender, receiver })
                if (task != null) { try { await task; } catch { } }
            while (outgoing.Reader.TryRead(out byte[]? packet))
                CryptographicOperations.ZeroMemory(packet);
            Events.Enqueue(new NetworkEvent("disconnected", default, reason));
        }
    }

    public bool Send(byte[] packet)
    {
        bool accepted = !cancellation.IsCancellationRequested && outgoing.Writer.TryWrite(packet);
        if (!accepted) CryptographicOperations.ZeroMemory(packet);
        return accepted;
    }

    private async Task SendLoopAsync(SslStream tls, CancellationToken token)
    {
        // Один отправитель сохраняет порядок команд. WriteAsync у Stream пишет весь переданный буфер.
        await foreach (byte[] packet in outgoing.Reader.ReadAllAsync(token))
        {
            try { await tls.WriteAsync(packet.AsMemory(), token); }
            finally { CryptographicOperations.ZeroMemory(packet); }
        }
    }

    private async Task ReceiveLoopAsync(SslStream tls, CancellationToken token)
    {
        byte[] data = new byte[8192];
        var framer = new LineBuffer();
        try
        {
            while (true)
            {
                int received = await tls.ReadAsync(data.AsMemory(), token);
                if (received == 0)
                {
                    if (framer.HasPartial)
                        throw new IOException("Соединение закрыто посреди сообщения.");
                    return;
                }
                foreach (string line in framer.Feed(data, received))
                {
                    using JsonDocument document = JsonDocument.Parse(line);
                    JsonElement packet = document.RootElement.Clone();
                    string type = packet.GetProperty("type").GetString()
                        ?? throw new InvalidDataException("Отсутствует тип сообщения.");
                    Events.Enqueue(new NetworkEvent(type, packet));
                }
            }
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public void StartUdp(long generation, byte[] id, byte[] key, int port)
    {
        lock (udpLock)
        {
            udp?.Dispose();
            udp = null;
            if (cancellation.IsCancellationRequested || local == null || remote == null)
            {
                CryptographicOperations.ZeroMemory(key);
                throw new IOException("Нет защищённого TCP-соединения.");
            }
            // UDP использует именно тот IPv4-адрес, что и TCP.
            udp = new UdpTransport(generation, id, key, local.Address,
                new IPEndPoint(remote.Address, port), Events.Enqueue);
            udp.Start();
        }
    }

    public void MarkUdpReady(long generation)
    {
        lock (udpLock)
            if (udp?.Generation == generation) udp.MarkReady();
    }

    public void StopUdp()
    {
        lock (udpLock)
        {
            udp?.Dispose();
            udp = null;
        }
    }

    public void Dispose()
    {
        cancellation.Cancel();
        outgoing.Writer.TryComplete();
        StopUdp();
        try { socket?.Shutdown(SocketShutdown.Both); } catch { }
        try { socket?.Dispose(); } catch { }
    }
}
