using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SpaceInvadersClient.Network;

// Отдельный UDP-сокет. Один экземпляр — один id/key, после перепривязки он уничтожается.
internal sealed class UdpTransport : IDisposable
{
    private readonly byte[] id, key;
    private readonly IPAddress local;
    private readonly IPEndPoint remote;
    private readonly Action<NetworkEvent> publish;
    private readonly CancellationTokenSource stop = new();
    private Socket? socket;
    private int confirmed;
    public long Generation { get; }

    internal UdpTransport(long generation, byte[] id, byte[] key, IPAddress local,
        IPEndPoint remote, Action<NetworkEvent> publish)
    {
        Generation = generation;
        this.id = id;
        this.key = key; // владение передано: очистка при завершении
        this.local = local;
        this.remote = remote;
        this.publish = publish;
    }

    public void Start() => _ = Task.Run(RunAsync);
    public void MarkReady() => Interlocked.Exchange(ref confirmed, 1);

    private async Task RunAsync()
    {
        Task? binding = null, receiving = null;
        try
        {
            using var active = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket = active;
            active.Bind(new IPEndPoint(local, 0));
            active.Connect(remote); // Фильтруем пакеты по IP/порту сервера.
            binding = BindLoop(active, stop.Token);
            receiving = ReceiveLoop(active, stop.Token);
            await await Task.WhenAny(binding, receiving);
        }
        catch (Exception ex)
        {
            if (!stop.IsCancellationRequested)
                publish(new NetworkEvent("udp_failed", default,
                    ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                        ? "libsodium недоступна; переключение на TCP." : "UDP недоступен; переключение на TCP.",
                    true, Generation));
        }
        finally
        {
            stop.Cancel();
            try { socket?.Dispose(); } catch { }
            foreach (Task? task in new[] { binding, receiving })
                if (task != null) { try { await task; } catch { } }
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private async Task BindLoop(Socket active, CancellationToken token)
    {
        byte[] bind = Encoding.ASCII.GetBytes("bind");
        while (Volatile.Read(ref confirmed) == 0)
        {
            byte[] packet = SecretBoxPacket.Encrypt(id, key, bind); // Новый nonce на каждую попытку.
            int sent = await active.SendAsync(packet.AsMemory(), SocketFlags.None, token);
            if (sent != packet.Length) throw new IOException("Не удалось отправить UDP bind.");
            await Task.Delay(500, token);
        }
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
    }

    private async Task ReceiveLoop(Socket active, CancellationToken token)
    {
        byte[] buffer = new byte[SecretBoxPacket.MaxPacket + 1];
        while (true)
        {
            int n;
            try { n = await active.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, token); }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.MessageSize) { continue; }
            if (Volatile.Read(ref confirmed) == 0 ||
                !SecretBoxPacket.TryDecrypt(buffer.AsSpan(0, n), id, key, out byte[] clear)) continue;
            try
            {
                using var doc = JsonDocument.Parse(clear);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("type", out var type)
                    && type.ValueKind == JsonValueKind.String && type.GetString() == "state")
                    publish(new NetworkEvent("state", root.Clone(), "", true, Generation));
            }
            catch (JsonException) { /* Повреждённый или неверный UDP-снимок игнорируется. */ }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
    }

    public void Dispose()
    {
        stop.Cancel();
        try { socket?.Dispose(); } catch { }
    }
}
