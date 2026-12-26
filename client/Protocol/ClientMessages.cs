using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SpaceInvadersClient.Protocol;

// Все команды протокола v2, JSON + LF.
public static class ClientMessages
{
    public const int Version = 2;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    public static bool ValidName(string name) =>
        Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,24}\z");
    private static bool ValidUtf8(string text, int min, int max)
    {
        if (text.Contains('\0')) return false;
        try { int n = StrictUtf8.GetByteCount(text); return n >= min && n <= max; }
        catch (EncoderFallbackException) { return false; }
    }
    public static bool ValidPassword(string password) => ValidUtf8(password, 8, 128);
    public static bool ValidChat(string message) => ValidUtf8(message, 1, 500);
    public static byte[] Register(string name, string password) => Authentication("register", name, password);
    public static byte[] Login(string name, string password) => Authentication("login", name, password);
    private static byte[] Authentication(string type, string name, string password)
    {
        if (!ValidName(name)) throw new ArgumentException("Некорректное имя.");
        if (!ValidPassword(password)) throw new ArgumentException("Пароль должен содержать 8–128 байт UTF-8 без NUL.");
        return Encode(new { type, name, password });
    }
    public static byte[] ListRooms() => Encode(new { type = "list_rooms" });
    public static byte[] CreateRoom() => Encode(new { type = "create_room" });
    public static byte[] JoinRoom(int id) => Encode(new { type = "join_room", room_id = id });
    public static byte[] PlayBot() => Encode(new { type = "play_bot" });
    public static byte[] ListMatches() => Encode(new { type = "list_matches" });
    public static byte[] Spectate(int id) => Encode(new { type = "spectate", room_id = id });
    public static byte[] LeaveRoom() => Encode(new { type = "leave_room" });
    public static byte[] Scores() => Encode(new { type = "scores" });
    public static byte[] Achievements() => Encode(new { type = "get_achievements" });
    public static byte[] UdpOffer() => Encode(new { type = "udp_offer" });
    public static byte[] UdpDisable() => Encode(new { type = "udp_disable" });
    public static byte[] Chat(string message)
    {
        if (!ValidChat(message)) throw new ArgumentException("Чат: 1–500 байт UTF-8 без NUL.");
        return Encode(new { type = "chat", message });
    }
    public static byte[] Input(int move, bool fire)
    {
        if (move is < -1 or > 1) throw new ArgumentOutOfRangeException(nameof(move));
        return Encode(new { type = "input", move, fire });
    }
    private static byte[] Encode<T>(T message)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message);
        try
        {
            if (json.Length > 4096) throw new InvalidDataException("Команда слишком длинная.");
            byte[] packet = new byte[json.Length + 1];
            json.CopyTo(packet, 0);
            packet[^1] = (byte)'\n';
            return packet;
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }
}
