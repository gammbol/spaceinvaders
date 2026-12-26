using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using SpaceInvadersClient.Network;

namespace SpaceInvadersClient.Tests;

public static class UdpSocketTests
{
    // Реальные UDP-датаграммы, секретный bind, MAC и маркировка поколения.
    public static async Task RunAsync()
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        CancellationToken token = limit.Token;
        using var server = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        server.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var events = new ConcurrentQueue<NetworkEvent>();
        byte[] id = RandomNumberGenerator.GetBytes(8), key = RandomNumberGenerator.GetBytes(32);
        try
        {
            using var channel = new UdpTransport(42,id,key.ToArray(),IPAddress.Loopback,
                (IPEndPoint)server.LocalEndPoint!,events.Enqueue);
            channel.Start();
            byte[] buffer = new byte[1201];
            EndPoint any = new IPEndPoint(IPAddress.Any,0);
            SocketReceiveFromResult received = await server.ReceiveFromAsync(buffer.AsMemory(),SocketFlags.None,any,token);
            SelfTests.Check(SecretBoxPacket.TryDecrypt(buffer.AsSpan(0,received.ReceivedBytes),id,key,out byte[] plaintext)
                && Encoding.ASCII.GetString(plaintext) == "bind", "Реальный UDP: зашифрованный bind");
            channel.MarkReady();
            byte[] state = Encoding.UTF8.GetBytes("""{"type":"state","room_id":1,"tick":1,"players":[],"projectiles":[],"barriers":[]}""");
            byte[] bad = SecretBoxPacket.Encrypt(id,key,state);
            bad[^1] ^= 1;
            await server.SendToAsync(bad.AsMemory(),SocketFlags.None,received.RemoteEndPoint,token);
            byte[] good = SecretBoxPacket.Encrypt(id,key,state);
            await server.SendToAsync(good.AsMemory(),SocketFlags.None,received.RemoteEndPoint,token);
            NetworkEvent? e;
            while (!events.TryDequeue(out e)) await Task.Delay(10,token);
            SelfTests.Check(e.Type == "state" && e.FromUdp && e.UdpGeneration == 42 &&
                e.Data.GetProperty("tick").GetInt64() == 1, "MAC и поколение реального UDP");
            await Task.Delay(100,token);
            SelfTests.Check(events.IsEmpty,"Повреждённая датаграмма проигнорирована");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
