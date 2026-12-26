using System.Text.Json;
using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Session;

public enum Screen { Connection, Connecting, Lobby, Waiting, Match, Result }
public record RoomEntry(int Id, string Host);
public record ScoreEntry(string Name, long Wins);
public record MatchResult(int Winner, string Reason, bool ScoreSaved);

// Состояния клиента и обработка протокола. Не зависит от WinForms.
public sealed class ClientSession
{
    private readonly Func<byte[], bool> send;
    private string requestedName = "";
    private readonly InputState input = new();
    private (int Move, bool Fire) lastInput = (0, false);
    private bool requestInitialScores;

    public Screen Phase { get; private set; } = Screen.Connection;
    public string? Pending { get; private set; }
    public DateTime Deadline { get; private set; }
    public string Status { get; private set; } = "Не подключено";
    public string PlayerName { get; private set; } = "";
    public int RoomId { get; private set; }
    public int You { get; private set; }
    public string[] Names { get; private set; } = new[] { "", "" };
    public RoomEntry[] Rooms { get; private set; } = Array.Empty<RoomEntry>();
    public ScoreEntry[] Scores { get; private set; } = Array.Empty<ScoreEntry>();
    public GameState? World { get; private set; }
    public MatchResult? Result { get; private set; }
    public bool LoggedIn => PlayerName.Length > 0;
    public bool Busy => Pending != null;
    public bool TimedOut => Busy && DateTime.UtcNow > Deadline;

    public ClientSession(Func<byte[], bool> send) => this.send = send;

    public void Begin(string name)
    {
        if (!ClientMessages.ValidName(name)) throw new ArgumentException("Некорректное имя.");
        Reset("Подключение к серверу...");
        requestedName = name;
        Phase = Screen.Connecting;
        Pending = "hello";
        Deadline = DateTime.UtcNow.AddSeconds(12);
    }

    public void Reset(string status)
    {
        Phase = Screen.Connection;
        Pending = null;
        Status = status;
        PlayerName = requestedName = "";
        RoomId = You = 0;
        Names = new[] { "", "" };
        Rooms = Array.Empty<RoomEntry>();
        Scores = Array.Empty<ScoreEntry>();
        World = null;
        Result = null;
        requestInitialScores = false;
        input.Clear();
        lastInput = (0, false);
    }

    private bool Request(string expected, byte[] command)
    {
        if (Busy) return false;
        Transmit(command);
        Pending = expected;
        Deadline = DateTime.UtcNow.AddSeconds(8);
        return true;
    }
    private void Transmit(byte[] packet)
    {
        if (!send(packet)) throw new IOException("Не удалось отправить команду.");
    }
    private void Complete(string response)
    {
        if (Pending == response) Pending = null;
    }

    public void RefreshRooms()
    {
        if (Phase == Screen.Lobby) Request("rooms", ClientMessages.ListRooms());
    }
    public void RefreshScores()
    {
        if (LoggedIn) Request("scores", ClientMessages.Scores());
    }
    public void CreateRoom()
    {
        if (Phase == Screen.Lobby) Request("room_created", ClientMessages.CreateRoom());
    }
    public void JoinRoom(int id)
    {
        if (Phase == Screen.Lobby) Request("match_start", ClientMessages.JoinRoom(id));
    }
    public void LeaveRoom()
    {
        if (Busy || Phase is not (Screen.Waiting or Screen.Match)) return;
        StopInput();
        Request("left_room", ClientMessages.LeaveRoom());
    }
    public void ReturnToLobby()
    {
        if (Busy || Phase != Screen.Result) return;
        Phase = Screen.Lobby;
        requestInitialScores = true;
        Status = "Вы в лобби.";
        RefreshRooms();
    }

    public void SetKey(ControlKey key, bool down)
    {
        if (Phase != Screen.Match || Pending == "left_room") return;
        input.Set(key, down);
        SendInputIfChanged();
    }
    public void StopInput()
    {
        input.Clear();
        SendInputIfChanged();
    }
    private void SendInputIfChanged()
    {
        if (Phase != Screen.Match || Pending == "left_room") return;
        var next = input.Current;
        if (next == lastInput) return;
        Transmit(ClientMessages.Input(next.Move, next.Fire));
        lastInput = next;
    }

    public void Handle(NetworkEvent e)
    {
        JsonElement data = e.Data;
        switch (e.Type)
        {
            case "connected":
                Status = "TCP-соединение установлено. Ожидаем hello.";
                break;
            case "hello":
                if (Pending != "hello" || data.GetProperty("version").GetInt32() != ClientMessages.Version)
                    throw new InvalidDataException("Несовместимая версия протокола или неожиданный hello.");
                Complete("hello");
                Request("logged_in", ClientMessages.Login(requestedName));
                break;
            case "logged_in":
                Complete("logged_in");
                PlayerName = data.GetProperty("name").GetString() ?? requestedName;
                Phase = Screen.Lobby;
                Status = "Вход выполнен.";
                requestInitialScores = true;
                RefreshRooms();
                break;
            case "rooms":
                Complete("rooms");
                Rooms = data.GetProperty("rooms").EnumerateArray()
                    .Select(r => new RoomEntry(r.GetProperty("id").GetInt32(),
                        r.GetProperty("host").GetString() ?? "?")).ToArray();
                Status = Rooms.Length == 0 ? "Нет ожидающих комнат. Создайте свою."
                    : $"Доступно комнат: {Rooms.Length}";
                if (requestInitialScores && !Busy)
                {
                    requestInitialScores = false;
                    RefreshScores();
                }
                break;
            case "room_created":
                Complete("room_created");
                RoomId = data.GetProperty("room_id").GetInt32();
                Phase = Screen.Waiting;
                Status = "Комната создана.";
                break;
            case "match_start":
                Complete("match_start");
                RoomId = data.GetProperty("room_id").GetInt32();
                You = data.GetProperty("you").GetInt32();
                Names = data.GetProperty("names").EnumerateArray()
                    .Select(n => n.GetString() ?? "?").ToArray();
                if (You is < 0 or > 1 || Names.Length != 2)
                    throw new InvalidDataException("Некорректные данные игроков.");
                input.Clear();
                lastInput = (0, false);
                World = null;
                Result = null;
                Phase = Screen.Match;
                Status = $"Матч №{RoomId}. Вы — игрок {You}.";
                break;
            case "state":
                if (Phase == Screen.Match) World = GameState.Parse(data);
                break;
            case "match_end":
                int winner = data.GetProperty("winner").GetInt32();
                if (winner is < -1 or > 1) throw new InvalidDataException("Некорректный победитель.");
                Result = new MatchResult(winner, data.GetProperty("reason").GetString() ?? "",
                    data.GetProperty("score_saved").GetBoolean());
                input.Clear();
                lastInput = (0, false);
                Phase = Screen.Result;
                Status = "Матч завершён.";
                break;
            case "left_room":
                Complete("left_room");
                input.Clear();
                lastInput = (0, false);
                // При сдаче: match_end, затем left_room. Результат не скрываем.
                if (Phase != Screen.Result)
                {
                    Phase = Screen.Lobby;
                    RefreshRooms();
                }
                break;
            case "scores":
                Complete("scores");
                Scores = data.GetProperty("scores").EnumerateArray()
                    .Select(s => new ScoreEntry(s.GetProperty("name").GetString() ?? "?",
                        s.GetProperty("wins").GetInt64())).ToArray();
                Status = "Рейтинг обновлён.";
                break;
            case "error":
                string code = data.GetProperty("code").GetString() ?? "";
                string message = data.GetProperty("message").GetString() ?? "";
                if (Phase == Screen.Connecting)
                    throw new InvalidDataException($"{message} ({code})");
                // input не имеет подтверждения; запоздалая invalid_state может
                // относиться к нему, а не к допустимому запросу scores/rooms.
                if (!(code == "invalid_state" && Pending is "scores" or "rooms"))
                    Pending = null;
                Status = $"Ошибка: {message} ({code})";
                break;
            default:
                throw new InvalidDataException("Неизвестный тип сообщения: " + e.Type);
        }
    }
}
