using System.Text;
using System.Text.Json;
using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.Tests;

public static class SelfTests
{
    private static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception("Тест не пройден: " + name);
    }

    private static NetworkEvent Packet(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement element = doc.RootElement.Clone();
        return new NetworkEvent(element.GetProperty("type").GetString()!, element);
    }

    private static string Text(byte[] command) => Encoding.UTF8.GetString(command);

    public static void Run()
    {
        TestFraming();
        TestCommands();
        TestInput();
        TestSession();
    }

    private static void TestFraming()
    {
        var buffer = new LineBuffer();
        byte[] all = Encoding.UTF8.GetBytes("{\"type\":\"error\",\"message\":\"Ошибка\"}\n{\"type\":\"hello\"}\n");
        var lines = new List<string>();
        foreach (byte b in all) lines.AddRange(buffer.Feed(new[] { b }, 1));
        Check(lines.Count == 2 && lines[0].Contains("Ошибка"), "Фрагменты UTF-8 по одному байту");
        var merged = new LineBuffer().Feed(all, all.Length).ToArray();
        Check(merged.SequenceEqual(lines), "Два сообщения в одном чтении");
        Check(!buffer.HasPartial, "Буфер очищен после LF");
    }

    private static void TestCommands()
    {
        Check(Text(ClientMessages.JoinRoom(12)) == "{\"type\":\"join_room\",\"room_id\":12}\n", "join_room");
        Check(Text(ClientMessages.Input(-1,true)) == "{\"type\":\"input\",\"move\":-1,\"fire\":true}\n", "input");
        Check(ClientMessages.ValidName("Alice_1") && !ClientMessages.ValidName("Алиса"), "Валидация имени");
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

    private static void TestSession()
    {
        var sent = new List<string>();
        var session = new ClientSession(packet => { sent.Add(Text(packet)); return true; });
        session.Begin("Alice");
        session.Handle(Packet("""{"type":"hello","version":1}"""));
        Check(sent.Last().Contains("\"login\""), "Приветствие и login");
        session.Handle(Packet("""{"type":"logged_in","name":"Alice"}"""));
        Check(session.Phase == Screen.Lobby && session.Pending == "rooms", "Вход в лобби");
        session.Handle(Packet("""{"type":"rooms","rooms":[]}"""));
        session.Handle(Packet("""{"type":"scores","scores":[]}"""));
        session.CreateRoom();
        session.Handle(Packet("""{"type":"room_created","room_id":7}"""));
        Check(session.Phase == Screen.Waiting && session.RoomId == 7, "Создание комнаты");
        session.Handle(Packet("""{"type":"match_start","room_id":7,"you":0,"names":["Alice","Bob"]}"""));
        session.Handle(Packet("""{"type":"state","tick":0,"players":[{"x":400,"y":40,"lives":3},{"x":400,"y":560,"lives":3}],"projectiles":[],"barriers":[]}"""));
        Check(session.Phase == Screen.Match && session.World?.Players.Length == 2, "Сразу match_start и state");
        session.SetKey(ControlKey.Right,true);
        session.SetKey(ControlKey.Fire,true);
        Check(sent.Last().Contains("\"move\":1,\"fire\":true"), "Полный input");
        session.StopInput();
        Check(sent.Last().Contains("\"move\":0,\"fire\":false"), "Остановка ввода");
        session.LeaveRoom();
        session.Handle(Packet("""{"type":"match_end","winner":1,"reason":"forfeit","score_saved":true}"""));
        Check(session.Phase == Screen.Result && session.Pending == "left_room", "Результат раньше left_room");
        session.Handle(Packet("""{"type":"left_room"}"""));
        Check(session.Phase == Screen.Result && !session.Busy, "Экран результата сохранён");
        session.ReturnToLobby();
        session.Handle(Packet("""{"type":"rooms","rooms":[{"id":9,"host":"Bob"}]}"""));
        session.Handle(Packet("""{"type":"scores","scores":[{"name":"Bob","wins":2147483648}]}"""));
        Check(session.Phase == Screen.Lobby && session.Rooms[0].Id == 9 && session.Scores[0].Wins == 2147483648L, "Возврат и рейтинг");
        session.JoinRoom(9);
        session.Handle(Packet("""{"type":"error","code":"room_unavailable","message":"Room unavailable"}"""));
        Check(!session.Busy && session.Phase == Screen.Lobby, "Ошибка входа освобождает запрос");
    }
}
