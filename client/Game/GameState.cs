using System.Text.Json;

namespace SpaceInvadersClient.Game;

public record Player(float X, float Y, int Lives);
public record Projectile(float X, float Y, int Owner);
public record Barrier(float X, float Y, int Hp);

// Модель полного снимка. Здесь НЕТ физики и игровой логики.
public record GameState(int RoomId, long Tick, Player[] Players, Projectile[] Projectiles, Barrier[] Barriers)
{
    private static float Coord(JsonElement e, string key)
    {
        float value = e.GetProperty(key).GetSingle();
        if (!float.IsFinite(value)) throw new InvalidDataException("Некорректная координата.");
        return value;
    }
    private static int Range(JsonElement e, string key, int min, int max)
    {
        int value = e.GetProperty(key).GetInt32();
        if (value < min || value > max) throw new InvalidDataException("Некорректное поле " + key);
        return value;
    }

    public static GameState Parse(JsonElement data)
    {
        var players = data.GetProperty("players").EnumerateArray()
            .Select(p => new Player(Coord(p,"x"), Coord(p,"y"), Range(p,"lives",0,3))).ToArray();
        var projectiles = data.GetProperty("projectiles").EnumerateArray()
            .Select(p => new Projectile(Coord(p,"x"), Coord(p,"y"), Range(p,"owner",0,1))).ToArray();
        var barriers = data.GetProperty("barriers").EnumerateArray()
            .Select(b => new Barrier(Coord(b,"x"), Coord(b,"y"), Range(b,"hp",0,3))).ToArray();
        if (players.Length != 2) throw new InvalidDataException("Ожидалось два игрока.");
        long tick = data.GetProperty("tick").GetInt64();
        if (tick < 0) throw new InvalidDataException("Некорректный tick.");
        return new GameState(data.GetProperty("room_id").GetInt32(), tick, players, projectiles, barriers);
    }
}
