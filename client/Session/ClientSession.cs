using System.Security.Cryptography;
using SpaceInvadersClient.Game;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Session;

// Состояния клиента и протокол. Не зависит от WinForms и не рассчитывает игровую физику.
public sealed partial class ClientSession
{
    private readonly Func<byte[], bool> send;
    private readonly Func<DateTime> clock;
    private string requestedName = "";
    private string requestedPassword = ""; // держим только до формирования login
    private bool registerFirst;
    private readonly InputState input = new();
    private (int Move, bool Fire) lastInput = (0, false);
    private readonly Queue<(string Expected, Func<byte[]> Command)> refreshQueue = new();
    private int? expectedRoom;
    private int pendingChatRoom;
    private string? pendingChat;
    private readonly HashSet<int> finishedRooms = new();
    private readonly Dictionary<int, long> roomTickFloor = new();
    private readonly Dictionary<int, (GameState State, bool Udp)> earlySnapshots = new();

    public Screen Phase { get; private set; } = Screen.Connection;
    public string? Pending { get; private set; }
    public DateTime Deadline { get; private set; }
    public string Status { get; private set; } = "Не подключено";
    public string PlayerName { get; private set; } = "";
    public int RoomId { get; private set; }
    public int You { get; private set; } = -1;
    public bool IsBot { get; private set; }
    public string[] Names { get; private set; } = new[] { "", "" };
    public RoomEntry[] Rooms { get; private set; } = Array.Empty<RoomEntry>();
    public MatchEntry[] Matches { get; private set; } = Array.Empty<MatchEntry>();
    public ScoreEntry[] Scores { get; private set; } = Array.Empty<ScoreEntry>();
    public string[] Achievements { get; private set; } = Array.Empty<string>();
    public ChatEntry[] Chat { get; private set; } = Array.Empty<ChatEntry>();
    public GameState? World { get; private set; }
    public MatchResult? Result { get; private set; }
    public bool LoggedIn => PlayerName.Length > 0;
    public bool Busy => Pending != null;
    public bool InRoom => Phase is Screen.Waiting or Screen.Match or Screen.Spectator;
    public bool InMatch => Phase is Screen.Match or Screen.Spectator;
    private DateTime Now => clock();

    public ClientSession(Func<byte[], bool> send,
        Action<long, byte[], byte[], int>? startUdp = null,
        Action<long>? markUdpReady = null, Action? stopUdp = null, Func<DateTime>? clock = null)
    {
        this.send = send;
        this.startUdp = startUdp;
        this.markUdpReady = markUdpReady;
        this.stopUdp = stopUdp;
        this.clock = clock ?? (() => DateTime.UtcNow);
    }

    public void Begin(string name, string password, bool register)
    {
        if (!ClientMessages.ValidName(name) || !ClientMessages.ValidPassword(password))
            throw new ArgumentException("Некорректное имя или пароль.");
        Reset("Подключение с TLS...");
        requestedName = name;
        requestedPassword = password;
        registerFirst = register;
        Phase = Screen.Connecting;
        Pending = "hello";
        Deadline = Now.AddSeconds(22);
    }

    public void Reset(string status)
    {
        Phase = Screen.Connection;
        Pending = null;
        Status = status;
        PlayerName = requestedName = requestedPassword = "";
        registerFirst = false;
        RoomId = 0;
        You = -1;
        Names = new[] { "", "" };
        IsBot = false;
        Rooms = Array.Empty<RoomEntry>();
        Matches = Array.Empty<MatchEntry>();
        Scores = Array.Empty<ScoreEntry>();
        Achievements = Array.Empty<string>();
        Chat = Array.Empty<ChatEntry>();
        World = null;
        Result = null;
        expectedRoom = null;
        pendingChat = null;
        pendingChatRoom = 0;
        refreshQueue.Clear();
        finishedRooms.Clear();
        roomTickFloor.Clear();
        earlySnapshots.Clear();
        ResetInput();
        ResetUdp();
    }

    private bool Request(string expected, byte[] command, int timeoutSeconds = 8)
    {
        if (Busy)
        {
            CryptographicOperations.ZeroMemory(command);
            return false;
        }
        Transmit(command);
        Pending = expected;
        Deadline = Now.AddSeconds(timeoutSeconds);
        return true;
    }

    private void Transmit(byte[] packet)
    {
        if (!send(packet))
        {
            CryptographicOperations.ZeroMemory(packet);
            throw new IOException("Не удалось отправить команду.");
        }
    }

    private void Complete(string response)
    {
        if (Pending == response) Pending = null;
    }

    private void Login()
    {
        try { Request("logged_in", ClientMessages.Login(requestedName, requestedPassword), 25); }
        finally { requestedPassword = ""; }
    }

    public void RefreshLobby()
    {
        if (Busy || Phase != Screen.Lobby) return;
        refreshQueue.Clear();
        refreshQueue.Enqueue(("rooms", ClientMessages.ListRooms));
        refreshQueue.Enqueue(("matches", ClientMessages.ListMatches));
        refreshQueue.Enqueue(("scores", ClientMessages.Scores));
        refreshQueue.Enqueue(("achievements", ClientMessages.Achievements));
        ContinueRequests();
    }
    public void RefreshRooms()
    {
        if (!Busy && Phase == Screen.Lobby) Request("rooms", ClientMessages.ListRooms());
    }
    public void RefreshMatches()
    {
        if (!Busy && Phase == Screen.Lobby) Request("matches", ClientMessages.ListMatches());
    }
    public void RefreshScores()
    {
        if (!Busy && LoggedIn) Request("scores", ClientMessages.Scores());
    }
    public void RefreshAchievements()
    {
        if (!Busy && LoggedIn) Request("achievements", ClientMessages.Achievements());
    }
    private void ContinueRequests()
    {
        if (Busy) return;
        if (TryDisableRequest()) return;
        if (Phase == Screen.Lobby && refreshQueue.TryDequeue(out var next))
            Request(next.Expected, next.Command());
        else if (Phase != Screen.Lobby) refreshQueue.Clear();
    }

    private void PrepareRoomRequest(int? target)
    {
        expectedRoom = target;
        earlySnapshots.Clear();
        Chat = Array.Empty<ChatEntry>();
        World = null;
        Result = null;
    }
    public void CreateRoom()
    {
        if (Busy || Phase != Screen.Lobby) return;
        PrepareRoomRequest(null);
        Request("room_created", ClientMessages.CreateRoom());
    }
    public void JoinRoom(int id)
    {
        if (Busy || Phase != Screen.Lobby) return;
        PrepareRoomRequest(id);
        Request("match_start", ClientMessages.JoinRoom(id));
    }
    public void PlayBot()
    {
        if (Busy || Phase != Screen.Lobby) return;
        PrepareRoomRequest(null);
        Request("match_start", ClientMessages.PlayBot());
    }
    public void Spectate(int id)
    {
        if (Busy || Phase != Screen.Lobby) return;
        PrepareRoomRequest(id);
        Request("spectate_start", ClientMessages.Spectate(id));
    }
    public void LeaveRoom()
    {
        if (Busy || !InRoom) return;
        StopInput();
        Request("left_room", ClientMessages.LeaveRoom());
    }
    public void ReturnToLobby()
    {
        if (Busy || Phase != Screen.Result) return;
        Phase = Screen.Lobby;
        Result = null;
        Status = "Вы в лобби.";
        RefreshLobby();
    }
    public bool SendChat(string message)
    {
        if (!InRoom || Busy) return false;
        if (!ClientMessages.ValidChat(message))
        {
            Status = "Сообщение чата: 1–500 байт UTF-8 без NUL.";
            return false;
        }
        pendingChat = message;
        pendingChatRoom = RoomId;
        return Request("chat", ClientMessages.Chat(message));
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
    private void ResetInput()
    {
        input.Clear();
        lastInput = (0, false);
    }
    private void SendInputIfChanged()
    {
        if (Phase != Screen.Match || Pending == "left_room") return;
        var next = input.Current;
        if (next == lastInput) return;
        Transmit(ClientMessages.Input(next.Move, next.Fire));
        lastInput = next;
    }

    private void ClearRoom()
    {
        if (World is { } last) roomTickFloor[last.RoomId] = last.Tick;
        RoomId = 0;
        expectedRoom = null;
        World = null;
        Chat = Array.Empty<ChatEntry>();
        earlySnapshots.Clear();
        ResetInput();
        ResetUdpRoomWatch();
    }

    // Вызывается таймером UI, не блокирует потоки сети.
    public void Poll()
    {
        if (Busy && Now > Deadline)
        {
            if (Pending == "udp_offer")
            {
                Pending = null;
                Fallback("Сервер не ответил на udp_offer.");
            }
            else throw new TimeoutException("Сервер не ответил вовремя. Ожидалось: " + Pending);
        }
        PollUdp();
        ContinueRequests();
    }
}
