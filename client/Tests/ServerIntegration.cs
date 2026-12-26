using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.Tests;

// Запускать ТОЛЬКО на учебном тестовом сервере: создаёт 3 аккаунта и сохраняет результаты матчей.
public static class ServerIntegration
{
    private sealed class TestClient : IDisposable
    {
        private readonly NetworkClient network = new();
        private readonly Task connection;
        public ClientSession Session { get; }
        public string Name { get; }
        public string Password { get; }
        public TestClient(string host,int port,TlsSettings tls,string name,string password,bool register)
        {
            Name = name; Password = password;
            Session = new ClientSession(network.Send,network.StartUdp,network.MarkUdpReady,network.StopUdp);
            Session.Begin(name,password,register);
            connection = network.Start(host,port,tls);
        }
        public void Pump()
        {
            while (network.Events.TryDequeue(out var e))
            {
                if (e.Type == "disconnected") throw new IOException(Name + ": " + e.Message);
                Session.Handle(e);
            }
            Session.Poll();
        }
        public async Task DisconnectAsync()
        {
            network.Dispose();
            await connection.WaitAsync(TimeSpan.FromSeconds(10));
        }
        public void Dispose() => network.Dispose();
    }

    private static async Task Until(Func<bool> done,string name,params TestClient[] clients)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(35);
        while (true)
        {
            foreach (var client in clients) client.Pump();
            if (done()) return;
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException(name + ": " +
                    string.Join("; ", clients.Select(c => c.Name + ": " + c.Session.Status)));
            await Task.Delay(25);
        }
    }
    private static bool Lobby(TestClient client) => client.Session.Phase == Screen.Lobby && !client.Session.Busy;
    private static bool Result(TestClient client) => client.Session.Phase == Screen.Result && !client.Session.Busy;

    public static async Task RunAsync(string host,int port,string tlsName,string? cert)
    {
        var tls = new TlsSettings(tlsName,cert);
        string suffix = Guid.NewGuid().ToString("N")[..9];
        using var a = new TestClient(host,port,tls,"testA_" + suffix,Guid.NewGuid().ToString("N"),true);
        using var b = new TestClient(host,port,tls,"testB_" + suffix,Guid.NewGuid().ToString("N"),true);
        using var viewer = new TestClient(host,port,tls,"testS_" + suffix,Guid.NewGuid().ToString("N"),true);
        await Until(() => Lobby(a) && Lobby(b) && Lobby(viewer),"Регистрация и вход",a,b,viewer);
        Console.WriteLine("OK: 3 accounts registered and logged in.");
        a.Session.RequestUdp();
        await Until(() => !a.Session.Busy && (a.Session.Udp is UdpMode.Ready or UdpMode.Disabled),"UDP offer/bind",a,b,viewer);
        Console.WriteLine("UDP: " + a.Session.Udp);
        a.Session.CreateRoom();
        await Until(() => a.Session.Phase == Screen.Waiting,"Создание комнаты",a,b,viewer);
        int room = a.Session.RoomId;
        a.Session.SendChat("integration waiting");
        await Until(() => a.Session.Chat.Any(c=>c.Message=="integration waiting")&&!a.Session.Busy,"Чат ожидания",a,b,viewer);
        b.Session.RefreshRooms();
        await Until(() => !b.Session.Busy && b.Session.Rooms.Any(r=>r.Id==room),"Список комнат",a,b,viewer);
        b.Session.JoinRoom(room);
        await Until(() => a.Session.InMatch && b.Session.InMatch && a.Session.World!=null && b.Session.World!=null,"Матч игроков",a,b,viewer);
        if (a.Session.Udp == UdpMode.Ready)
        {
            a.Session.DisableUdp();
            await Until(() => a.Session.Udp==UdpMode.Disabled && !a.Session.Busy,"udp_disable",a,b,viewer);
            long tick = a.Session.World?.Tick ?? -1;
            await Until(() => a.Session.World?.Tick > tick,"Продолжаются снимки TCP",a,b,viewer);
        }
        viewer.Session.RefreshMatches();
        await Until(() => !viewer.Session.Busy && viewer.Session.Matches.Any(m=>m.Id==room),"Список матчей",a,b,viewer);
        viewer.Session.Spectate(room);
        await Until(() => viewer.Session.Phase==Screen.Spectator && viewer.Session.World!=null,"Зритель",a,b,viewer);
        viewer.Session.SetKey(ControlKey.Fire,true);
        viewer.Session.SendChat("integration spectator");
        await Until(() => a.Session.Chat.Any(c=>c.Message=="integration spectator") &&
            b.Session.Chat.Any(c=>c.Message=="integration spectator") && !viewer.Session.Busy,"Чат зрителя",a,b,viewer);
        a.Session.SetKey(ControlKey.Right,true);
        a.Session.SetKey(ControlKey.Fire,true);
        long oldTick = a.Session.World!.Tick;
        await Until(() => a.Session.World?.Tick > oldTick,"Ввод и снимки",a,b,viewer);
        a.Session.StopInput();
        a.Session.LeaveRoom();
        await Until(() => Result(a) && Result(b) && Result(viewer),"Сдача и результат зрителя",a,b,viewer);
        SelfTests.Check(b.Session.Result?.Winner==b.Session.You,"Победа второго игрока");
        b.Session.RefreshAchievements();
        await Until(() => !b.Session.Busy && b.Session.Achievements.Contains("first_win"),"Первая победа",a,b,viewer);
        b.Session.RefreshScores();
        await Until(() => !b.Session.Busy,"Рейтинг после матча",a,b,viewer);
        Console.WriteLine("OK: rooms, match, chat, spectator, result, achievements, scores.");

        a.Session.ReturnToLobby(); b.Session.ReturnToLobby(); viewer.Session.ReturnToLobby();
        await Until(() => Lobby(a)&&Lobby(b)&&Lobby(viewer),"Возврат в лобби",a,b,viewer);
        a.Session.PlayBot();
        await Until(() => a.Session.Phase==Screen.Match && a.Session.IsBot && a.Session.World!=null,"Матч с ботом",a,b,viewer);
        a.Session.LeaveRoom();
        await Until(() => Result(a),"Результат бота",a,b,viewer);
        a.Session.ReturnToLobby();
        await Until(() => Lobby(a),"После бота",a,b,viewer);
        a.Session.CreateRoom();
        await Until(() => a.Session.Phase==Screen.Waiting,"Вторая комната",a,b,viewer);
        b.Session.JoinRoom(a.Session.RoomId);
        await Until(() => a.Session.InMatch && b.Session.InMatch,"Второй матч",a,b,viewer);
        await a.DisconnectAsync();
        await Until(() => Result(b),"Отключение игрока",b,viewer);
        SelfTests.Check(b.Session.Result?.Reason=="disconnect","Причина disconnect");
        using var relog = new TestClient(host,port,tls,a.Name,a.Password,false);
        await Until(() => Lobby(relog),"Повторный вход",relog,b,viewer);
        Console.WriteLine("OK: bot, disconnect, re-login. Restart server and repeat login manually to verify persistence.");
    }
}
