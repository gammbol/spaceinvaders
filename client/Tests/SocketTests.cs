using System.Net;
using System.Net.Sockets;
using System.Text;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Tests;

// Синтетический сервер на loopback: не является серверной частью проекта.
public static class SocketTests
{
    public static async Task RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        CancellationToken token = timeout.Token;
        using var listener = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(1);
        int port = ((IPEndPoint)listener.LocalEndPoint!).Port;
        using var client = new NetworkClient();
        Task work = client.Start("127.0.0.1", port);
        using Socket peer = await listener.AcceptAsync(token);
        await SendAll(peer, "{\"type\":\"hel", token);
        await Task.Delay(20, token);
        await SendAll(peer, "lo\",\"version\":1}\n{\"type\":\"rooms\",\"rooms\":[]}\n", token);
        var seen = new List<string>();
        while (seen.Count < 3)
        {
            if (client.Events.TryDequeue(out NetworkEvent? e)) seen.Add(e.Type);
            else await Task.Delay(5, token);
        }
        if (!seen.SequenceEqual(new[] { "connected", "hello", "rooms" }))
            throw new Exception("События сокета получены не в ожидаемом порядке.");
        if (!client.Send(ClientMessages.Login("Alice")) || !client.Send(ClientMessages.ListRooms()))
            throw new Exception("Не удалось поставить команды в очередь.");
        byte[] buffer = new byte[128];
        var framer = new LineBuffer();
        var lines = new List<string>();
        while (lines.Count < 2)
        {
            int n = await peer.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, token);
            if (n == 0) throw new IOException("Сокет закрылся до получения команд.");
            lines.AddRange(framer.Feed(buffer, n));
        }
        if (!lines.SequenceEqual(new[] { "{\"type\":\"login\",\"name\":\"Alice\"}", "{\"type\":\"list_rooms\"}" }))
            throw new Exception("Нарушен формат или порядок отправленных команд.");
        peer.Shutdown(SocketShutdown.Both);
        peer.Close();
        await work.WaitAsync(token);
        if (!client.Events.TryDequeue(out NetworkEvent? last) || last.Type != "disconnected")
            throw new Exception("Нет события завершения соединения.");
    }

    private static async Task SendAll(Socket peer, string text, CancellationToken token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        int offset = 0;
        while (offset < bytes.Length)
        {
            int n = await peer.SendAsync(bytes.AsMemory(offset), SocketFlags.None, token);
            if (n == 0) throw new IOException("Сокет закрыт.");
            offset += n;
        }
    }
}
