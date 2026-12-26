using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading.Channels;

namespace SpaceInvadersClient.Network;

// Один экземпляр — одно клиентское TCP-соединение.
// Только Socket: никаких TcpClient, NetworkStream или HTTP.
public sealed class NetworkClient : IDisposable
{
    private readonly CancellationTokenSource cancellation = new();
    private readonly Channel<byte[]> outgoing = Channel.CreateUnbounded<byte[]>(
        new UnboundedChannelOptions { SingleReader = true });
    private Socket? socket;
    private int started;
    public ConcurrentQueue<NetworkEvent> Events { get; } = new();

    public Task Start(string host, int port)
    {
        if (Interlocked.Exchange(ref started, 1) != 0)
            throw new InvalidOperationException("Соединение уже запущено.");
        return Task.Run(() => RunAsync(host, port));
    }

    private async Task RunAsync(string host, int port)
    {
        string reason = "Соединение закрыто.";
        Task? sender = null, receiver = null;
        try
        {
            using Socket active = new(AddressFamily.InterNetworkV6,
                SocketType.Stream, ProtocolType.Tcp) { DualMode = true, NoDelay = true };
            socket = active;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                await active.ConnectAsync(host, port, timeout.Token);
            }
            Events.Enqueue(new NetworkEvent("connected", default));
            sender = SendLoopAsync(active, cancellation.Token);
            receiver = ReceiveLoopAsync(active, cancellation.Token);
            Task finished = await Task.WhenAny(sender, receiver);
            await finished;
            reason = "Сервер закрыл соединение.";
        }
        catch (OperationCanceledException)
        {
            reason = cancellation.IsCancellationRequested
                ? "Соединение закрыто." : "Истекло время подключения.";
        }
        catch (Exception ex) { reason = "Ошибка соединения: " + ex.Message; }
        finally
        {
            cancellation.Cancel();
            outgoing.Writer.TryComplete();
            try { socket?.Dispose(); } catch { }
            foreach (Task? task in new[] { sender, receiver })
                if (task != null) { try { await task; } catch { } }
            Events.Enqueue(new NetworkEvent("disconnected", default, reason));
        }
    }

    public bool Send(byte[] packet) =>
        !cancellation.IsCancellationRequested && outgoing.Writer.TryWrite(packet);

    private async Task SendLoopAsync(Socket active, CancellationToken token)
    {
        // Один отправитель сохраняет порядок команд, включая отпускание клавиш.
        await foreach (byte[] packet in outgoing.Reader.ReadAllAsync(token))
        {
            int offset = 0;
            while (offset < packet.Length)
            {
                int sent = await active.SendAsync(packet.AsMemory(offset), SocketFlags.None, token);
                if (sent == 0) throw new IOException("Сокет закрыт.");
                offset += sent;
            }
        }
    }

    private async Task ReceiveLoopAsync(Socket active, CancellationToken token)
    {
        byte[] data = new byte[8192];
        var framer = new LineBuffer();
        while (true)
        {
            int received = await active.ReceiveAsync(data.AsMemory(), SocketFlags.None, token);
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

    public void Dispose()
    {
        cancellation.Cancel();
        outgoing.Writer.TryComplete();
        try { socket?.Shutdown(SocketShutdown.Both); } catch { }
        try { socket?.Dispose(); } catch { }
    }
}
