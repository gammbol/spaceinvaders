using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.Tests;

// Checks the real client transport and session against the C++ server.
public static class ServerIntegration
{
    private sealed class Peer : IDisposable
    {
        public readonly NetworkClient Network = new();
        public readonly ClientSession Session;
        public Peer(string name, int port)
        {
            Session = new ClientSession(Network.Send);
            Session.Begin(name);
            _ = Network.Start("127.0.0.1", port);
        }
        public void Dispose() => Network.Dispose();
    }

    private static async Task WaitFor(Peer peer, Func<bool> ready, string description)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            while (peer.Network.Events.TryDequeue(out NetworkEvent? e))
            {
                if (e.Type == "disconnected") throw new IOException(e.Message);
                peer.Session.Handle(e);
            }
            if (ready()) return;
            if (peer.Session.TimedOut) throw new TimeoutException(peer.Session.Status);
            await Task.Delay(10);
        }
        throw new TimeoutException("Не дождались: " + description);
    }

    public static async Task RunAsync(string executable)
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)probe.LocalEndPoint!).Port;
        probe.Close();
        string dir = Path.Combine(Path.GetTempPath(), "space-integration-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        try
        {
            var start = new ProcessStartInfo(Path.GetFullPath(executable))
            {
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            start.ArgumentList.Add(port.ToString());
            start.ArgumentList.Add(Path.Combine(dir, "scores.json"));
            using Process server = Process.Start(start) ?? throw new IOException("Не удалось запустить сервер.");
            try
            {
                string? line = await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
                if (line == null || !line.Contains("Listening")) throw new IOException("Сервер не запустился.");
                using var alice = new Peer("Alice", port);
                using var bob = new Peer("Bob", port);
                await Task.WhenAll(
                    WaitFor(alice, () => alice.Session.Phase == Screen.Lobby && !alice.Session.Busy, "вход Alice"),
                    WaitFor(bob, () => bob.Session.Phase == Screen.Lobby && !bob.Session.Busy, "вход Bob"));
                alice.Session.CreateRoom();
                await WaitFor(alice, () => alice.Session.Phase == Screen.Waiting, "создание комнаты");
                bob.Session.JoinRoom(alice.Session.RoomId);
                await Task.WhenAll(
                    WaitFor(alice, () => alice.Session.Phase == Screen.Match && alice.Session.World != null, "матч Alice"),
                    WaitFor(bob, () => bob.Session.Phase == Screen.Match && bob.Session.World != null, "матч Bob"));
                bob.Session.LeaveRoom();
                await Task.WhenAll(
                    WaitFor(alice, () => alice.Session.Phase == Screen.Result, "результат Alice"),
                    WaitFor(bob, () => bob.Session.Phase == Screen.Result && !bob.Session.Busy, "результат Bob"));
                if (alice.Session.Result is not { Winner: 0, Reason: "forfeit", ScoreSaved: true })
                    throw new Exception("Неверный результат матча.");
                alice.Session.RefreshScores();
                await WaitFor(alice, () => !alice.Session.Busy, "рейтинг");
                if (!alice.Session.Scores.Any(s => s.Name == "Alice" && s.Wins == 1))
                    throw new Exception("Победа отсутствует в рейтинге.");
            }
            finally
            {
                if (!server.HasExited) server.Kill();
                await server.WaitForExitAsync();
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
