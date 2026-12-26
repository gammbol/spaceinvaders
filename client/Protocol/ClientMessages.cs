using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpaceInvadersClient.Protocol;

// Все команды клиента собраны по PROTOCOL.md v1 в одном месте.
public static class ClientMessages
{
    public const int Version = 1;
    public static bool ValidName(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,24}\z");

    public static byte[] Login(string name)
    {
        if (!ValidName(name)) throw new ArgumentException("Некорректное имя.");
        return Encode(new { type = "login", name });
    }
    public static byte[] ListRooms() => Encode(new { type = "list_rooms" });
    public static byte[] CreateRoom() => Encode(new { type = "create_room" });
    public static byte[] JoinRoom(int id) => Encode(new { type = "join_room", room_id = id });
    public static byte[] LeaveRoom() => Encode(new { type = "leave_room" });
    public static byte[] Scores() => Encode(new { type = "scores" });
    public static byte[] Input(int move, bool fire)
    {
        if (move is < -1 or > 1) throw new ArgumentOutOfRangeException(nameof(move));
        return Encode(new { type = "input", move, fire });
    }

    private static byte[] Encode<T>(T message)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message);
        if (json.Length > 4096) throw new InvalidDataException("Команда слишком длинная.");
        byte[] packet = new byte[json.Length + 1];
        json.CopyTo(packet, 0);
        packet[^1] = (byte)'\n';
        return packet;
    }
}
