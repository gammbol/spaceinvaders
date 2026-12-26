using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.Tests;

public static class SelfTests
{
    internal static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Тест не пройден: " + name);
    }

    internal static NetworkEvent Packet(string json, bool udp = false, long generation = 0)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement element = doc.RootElement.Clone();
        return new NetworkEvent(element.GetProperty("type").GetString()!, element, "", udp, generation);
    }
    private static string Text(byte[] command) => Encoding.UTF8.GetString(command);
    private static string Kind(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("type").GetString()!;
    }
    private static string Snapshot(int room, long tick) => JsonSerializer.Serialize(new
    {
        type = "state", room_id = room, tick,
        players = new[] { new { x = 400, y = 40, lives = 3 }, new { x = 400, y = 560, lives = 3 } },
        projectiles = Array.Empty<object>(), barriers = Array.Empty<object>()
    });

    public static void Run()
    {
        TestFraming();
        TestCommands();
        TestInput();
        TestSession();
        TestUdpSession();
        TestCrypto();
    }

    private static void TestFraming()
    {
        var buffer = new LineBuffer();
        byte[] all = Encoding.UTF8.GetBytes("{\"type\":\"error\",\"message\":\"Ошибка\"}\n{\"type\":\"hello\"}\n");
        var lines = new List<string>();
        foreach (byte b in all) lines.AddRange(buffer.Feed(new[] { b }, 1));
        Check(lines.Count == 2 && lines[0].Contains("Ошибка"), "Фрагменты UTF-8 по одному байту");
        Check(new LineBuffer().Feed(all, all.Length).SequenceEqual(lines), "Два сообщения в одном чтении");
        Check(!buffer.HasPartial, "Буфер очищен после LF");
    }
    private static void TestCommands()
    {
        Check(Text(ClientMessages.JoinRoom(12)) == "{\"type\":\"join_room\",\"room_id\":12}\n", "join_room");
        Check(Text(ClientMessages.Spectate(12)) == "{\"type\":\"spectate\",\"room_id\":12}\n", "spectate");
        Check(Text(ClientMessages.Input(-1,true)) == "{\"type\":\"input\",\"move\":-1,\"fire\":true}\n", "input");
        Check(Kind(Text(ClientMessages.Register("Alice","testPass123"))) == "register", "register");
        Check(Kind(Text(ClientMessages.Login("Alice","testPass123"))) == "login", "login");
        Check(ClientMessages.ValidName("Alice_1") && !ClientMessages.ValidName("Алиса"), "ASCII-имя");
        Check(ClientMessages.ValidPassword("12345678") && ClientMessages.ValidPassword("яяяя") &&
            !ClientMessages.ValidPassword("1234567") && !ClientMessages.ValidPassword("1234567\0") &&
            !ClientMessages.ValidPassword(new string('я',65)), "Пароль: длина UTF-8 и NUL");
        Check(ClientMessages.ValidChat(new string('я',250)) &&
            !ClientMessages.ValidChat(new string('я',251)) && !ClientMessages.ValidChat(""), "Чат: длина UTF-8");
        Check(Kind(Text(ClientMessages.PlayBot())) == "play_bot" &&
            Kind(Text(ClientMessages.ListMatches())) == "list_matches" &&
            Kind(Text(ClientMessages.Achievements())) == "get_achievements" &&
            Kind(Text(ClientMessages.UdpOffer())) == "udp_offer" &&
            Kind(Text(ClientMessages.UdpDisable())) == "udp_disable", "Команды v2");
    }
    private static void TestInput()
    {
        var keys = new InputState();
        keys.Set(ControlKey.Left, true);
        Check(keys.Current == (-1,false), "Движение влево");
        keys.Set(ControlKey.Right, true);
        Check(keys.Current == (0,false), "Обе клавиши");
        keys.Set(ControlKey.Fire,true);
        Check(keys.Current == (0,true), "Огонь");
        keys.Set(ControlKey.Left,false);
        Check(keys.Current == (1,true), "Отпускание");
        keys.Clear();
        Check(keys.Current == (0,false), "Сброс");
    }

    private static void FinishRefresh(ClientSession session)
    {
        session.Handle(Packet("""{"type":"rooms","rooms":[{"id":9,"host":"Bob"}]}"""));
        session.Handle(Packet("""{"type":"matches","matches":[{"id":10,"names":["Bob","Bot"],"bot":true,"spectators":1}]}"""));
        session.Handle(Packet("""{"type":"scores","scores":[{"name":"Bob","wins":1}]}"""));
        session.Handle(Packet("""{"type":"achievements","unlocked":["first_win"]}"""));
        Check(!session.Busy, "Очередь обновления лобби завершена");
    }
    private static void Login(ClientSession session, bool register)
    {
        session.Begin("Alice","testPass123",register);
        session.Handle(Packet("""{"type":"hello","version":2}"""));
        if (register) session.Handle(Packet("""{"type":"registered","name":"Alice"}"""));
        session.Handle(Packet("""{"type":"logged_in","name":"Alice"}"""));
        FinishRefresh(session);
    }

    private static void TestSession()
    {
        var sent = new List<string>();
        var session = new ClientSession(packet => { sent.Add(Text(packet)); return true; });
        session.Begin("Alice","testPass123",true);
        session.Handle(Packet("""{"type":"hello","version":2}"""));
        Check(Kind(sent.Last()) == "register" && session.Pending == "registered", "Регистрация до входа");
        session.Handle(Packet("""{"type":"registered","name":"Alice"}"""));
        Check(Kind(sent.Last()) == "login" && session.Pending == "logged_in", "Вход после registered");
        session.Handle(Packet("""{"type":"logged_in","name":"Alice"}"""));
        Check(session.Phase == Screen.Lobby && session.Pending == "rooms", "Вход в лобби");
        FinishRefresh(session);
        Check(session.Matches.Single().Bot && session.Achievements.Single() == "first_win", "Матчи и достижения");
        session.CreateRoom();
        session.Handle(Packet("""{"type":"room_created","room_id":7}"""));
        Check(session.Phase == Screen.Waiting && session.RoomId == 7, "Создание комнаты");
        Check(session.SendChat("Привет"), "Чат в ожидании");
        session.Handle(Packet("""{"type":"chat","room_id":7,"from":"Bob","message":"Привет"}"""));
        Check(session.Pending == "chat", "Чужой чат не подтверждает наш");
        session.Handle(Packet("""{"type":"chat","room_id":7,"from":"Alice","message":"Привет"}"""));
        Check(!session.Busy && session.Chat.Length == 2, "Эхо своего чата");
        session.Handle(Packet(Snapshot(7, 3)));
        session.Handle(Packet("""{"type":"match_start","room_id":7,"you":0,"names":["Alice","Bob"],"bot":false}"""));
        Check(session.World?.Tick == 3 && session.Chat.Length == 2, "Ранний снимок и чат ожидания");
        session.Handle(Packet(Snapshot(7,5)));
        session.Handle(Packet(Snapshot(7,4)));
        session.Handle(Packet(Snapshot(999,100)));
        Check(session.World?.Tick == 5, "Неверная комната и старый tick");
        session.SetKey(ControlKey.Right,true);
        session.SetKey(ControlKey.Fire,true);
        Check(sent.Last().Contains("\"move\":1,\"fire\":true"), "Полный input");
        session.StopInput();
        Check(sent.Last().Contains("\"move\":0,\"fire\":false"), "Остановка ввода");

        session.LeaveRoom();
        session.Handle(Packet("""{"type":"match_end","room_id":7,"winner":1,"reason":"forfeit","score_saved":true}"""));
        Check(session.Phase == Screen.Result && session.Pending == "left_room" &&
            session.World == null && session.RoomId == 0, "Результат раньше left_room, состояние очищено");
        session.Handle(Packet("""{"type":"achievements","unlocked":["first_win","ten_matches"]}"""));
        session.Handle(Packet("""{"type":"left_room"}"""));
        Check(session.Phase == Screen.Result && !session.Busy &&
            session.Achievements.Contains("ten_matches"), "Результат, achievements, left_room");
        session.ReturnToLobby(); FinishRefresh(session);

        session.Spectate(10);
        session.Handle(Packet("""{"type":"spectate_start","room_id":10,"names":["Bob","Bot"],"bot":true}"""));
        int before = sent.Count;
        session.SetKey(ControlKey.Fire,true);
        session.SetKey(ControlKey.Right,true);
        session.StopInput();
        Check(session.Phase == Screen.Spectator && session.You == -1 && sent.Count == before, "Зритель не отправляет input");
        Check(session.SendChat("Watching"), "Чат зрителя");
        session.Handle(Packet("""{"type":"chat","room_id":10,"from":"Alice","message":"Watching"}"""));
        session.LeaveRoom();
        session.Handle(Packet("""{"type":"left_room"}"""));
        FinishRefresh(session);
        Check(session.Phase == Screen.Lobby && session.World == null && session.Result == null, "Выход зрителя без результата");
        session.Spectate(10);
        session.Handle(Packet("""{"type":"spectate_start","room_id":10,"names":["Bob","Bot"],"bot":true}"""));
        session.Handle(Packet("""{"type":"match_end","room_id":10,"winner":0,"reason":"destroyed","score_saved":true}"""));
        Check(session.Result?.WasSpectator == true, "Зритель получает match_end");
        session.ReturnToLobby(); FinishRefresh(session);
        session.PlayBot();
        session.Handle(Packet("""{"type":"match_start","room_id":11,"you":0,"names":["Alice","Bot"],"bot":true}"""));
        Check(session.IsBot && session.Phase == Screen.Match, "Игра с ботом");
        session.Handle(Packet("""{"type":"match_end","room_id":11,"winner":0,"reason":"destroyed","score_saved":false}"""));
        Check(session.Result?.ScoreSaved == false, "Ошибка сохранения результата");
        session.ReturnToLobby(); FinishRefresh(session);
        session.JoinRoom(9);
        session.Handle(Packet("""{"type":"error","code":"room_unavailable","message":"Room unavailable"}"""));
        Check(!session.Busy && session.Phase == Screen.Lobby && session.Status.Contains("room_unavailable"), "Ошибка входа");
    }

    private static void TestUdpSession()
    {
        var sent = new List<string>();
        DateTime now = new(2026,1,1,0,0,0,DateTimeKind.Utc);
        long started = 0, ready = 0;
        int stopped = 0;
        var session = new ClientSession(packet => { sent.Add(Text(packet)); return true; },
            (generation,id,key,port) =>
            { Check(id.Length == 8 && key.Length == 32 && port == 7777,"Параметры offer"); started = generation; CryptographicOperations.ZeroMemory(key); },
            generation => ready = generation, () => stopped++, () => now);
        Login(session,false);
        string offer = "{\"type\":\"udp_offer\",\"id\":\"0102030405060708\",\"key\":\"" +
            new string('a',64) + "\",\"port\":7777}";
        session.RequestUdp();
        session.Handle(Packet(offer));
        Check(session.Udp == UdpMode.Binding && started == session.UdpGeneration, "Запуск bind");
        session.Handle(Packet("""{"type":"udp_ready","id":"FFFFFFFFFFFFFFFF"}"""));
        Check(session.Udp == UdpMode.Binding, "Чужой id");
        session.Handle(Packet("""{"type":"udp_ready","id":"0102030405060708"}"""));
        Check(session.Udp == UdpMode.Ready && ready == session.UdpGeneration, "Подтверждённый UDP");
        long old = session.UdpGeneration;
        session.JoinRoom(9);
        session.Handle(Packet(Snapshot(9,4),true,old));
        session.Handle(Packet("""{"type":"match_start","room_id":9,"you":1,"names":["Bob","Alice"],"bot":false}"""));
        Check(session.World?.Tick == 4, "UDP раньше match_start");
        session.Handle(Packet(Snapshot(9,7),true,old));
        session.Handle(Packet(Snapshot(9,6),true,old));
        session.Handle(Packet(Snapshot(9,7),true,old));
        session.Handle(Packet(Snapshot(8,99),true,old));
        session.Handle(Packet(Snapshot(9,8)));
        Check(session.World?.Tick == 8, "Перестановка, дубликат и TCP/UDP tick");
        now = now.AddSeconds(4);
        session.Poll();
        Check(session.Udp == UdpMode.Disabling && Kind(sent.Last()) == "udp_disable", "Fallback при потере UDP");
        session.Handle(Packet(Snapshot(9,100),true,old));
        Check(session.World?.Tick == 8, "Игнорирование старого поколения");
        session.Handle(Packet("""{"type":"udp_disabled"}"""));
        session.Handle(Packet(Snapshot(9,9)));
        Check(session.Udp == UdpMode.Disabled && session.World?.Tick == 9, "Продолжение TCP");
        session.RequestUdp();
        session.Handle(Packet(offer.Replace("0102030405060708","1112131415161718")));
        session.Handle(Packet("""{"type":"udp_ready","id":"1112131415161718"}"""));
        long fresh = session.UdpGeneration;
        Check(fresh != old && session.Udp == UdpMode.Ready, "Перепривязка");
        session.Handle(Packet(Snapshot(9,500),true,old));
        session.Handle(Packet(Snapshot(9,10),true,fresh));
        Check(session.World?.Tick == 10, "Новый ключ / поколение");
        session.Handle(Packet("""{"type":"match_end","room_id":9,"winner":0,"reason":"destroyed","score_saved":true}"""));
        session.Handle(Packet(Snapshot(9,11),true,fresh));
        Check(session.World == null && session.Phase == Screen.Result, "Запоздалый UDP после матча");
        session.RequestUdp();
        session.Handle(Packet(offer));
        now = now.AddSeconds(5);
        session.Poll();
        Check(session.Udp == UdpMode.Disabling && stopped > 0, "Тайм-аут bind");
    }

    private static void TestCrypto()
    {
        byte[] reference = Convert.FromHexString("0102030405060708000102030405060708090a0b0c0d0e0f1011121314151617eb56073caad24aa328f7f893599c08e73c96562b");
        byte[] referenceKey = Enumerable.Range(0,32).Select(n => (byte)n).ToArray();
        byte[] referenceId = Enumerable.Range(1,8).Select(n => (byte)n).ToArray();
        Check(SecretBoxPacket.TryDecrypt(reference,referenceId,referenceKey,out byte[] referencePlain)
            && Encoding.ASCII.GetString(referencePlain) == "bind", "Контрольный пакет официальной libsodium");
        CryptographicOperations.ZeroMemory(referenceKey);
        byte[] id = RandomNumberGenerator.GetBytes(8), key = RandomNumberGenerator.GetBytes(32);
        try
        {
            byte[] plain = Encoding.UTF8.GetBytes("bind");
            byte[] packet = SecretBoxPacket.Encrypt(id,key,plain);
            byte[] second = SecretBoxPacket.Encrypt(id,key,plain);
            Check(packet.Length == 52 && !packet.AsSpan(8,24).SequenceEqual(second.AsSpan(8,24)), "Формат bind + уникальный nonce");
            Check(SecretBoxPacket.TryDecrypt(packet,id,key,out byte[] clear) && clear.SequenceEqual(plain), "MAC + расшифровка");
            packet[^1] ^= 0x80;
            Check(!SecretBoxPacket.TryDecrypt(packet,id,key,out _), "Повреждённый MAC/шифротекст");
            Check(!SecretBoxPacket.TryDecrypt(second,RandomNumberGenerator.GetBytes(8),key,out _), "Неверный id");
            Check(!SecretBoxPacket.TryDecrypt(second,id,RandomNumberGenerator.GetBytes(32),out _), "Неверный ключ");
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
