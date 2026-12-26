using System.Text.Json;
using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;

namespace SpaceInvadersClient.Session;

public sealed partial class ClientSession
{
    public void Handle(NetworkEvent e)
    {
        // Только события текущей UDP-привязки; старый ключ/пакет не может изменить состояние комнаты.
        if (e.FromUdp && e.UdpGeneration != UdpGeneration) return;
        JsonElement data = e.Data;
        switch (e.Type)
        {
            case "connected":
                Status = "TLS-соединение установлено. Ожидаем hello.";
                break;
            case "hello":
                if (Pending != "hello" || data.GetProperty("version").GetInt32() != ClientMessages.Version)
                    throw new InvalidDataException("Сервер не использует протокол v2.");
                Complete("hello");
                if (registerFirst)
                    Request("registered", ClientMessages.Register(requestedName, requestedPassword), 25);
                else Login();
                break;
            case "registered":
                if (Pending != "registered") throw new InvalidDataException("Неожиданный registered.");
                Complete("registered");
                Status = "Аккаунт создан. Выполняем вход...";
                Login();
                break;
            case "logged_in":
                if (Pending != "logged_in") throw new InvalidDataException("Неожиданный logged_in.");
                Complete("logged_in");
                PlayerName = data.GetProperty("name").GetString() ?? requestedName;
                requestedPassword = "";
                Phase = Screen.Lobby;
                Status = "Вход выполнен.";
                RefreshLobby();
                break;
            case "rooms":
                Complete("rooms");
                Rooms = data.GetProperty("rooms").EnumerateArray()
                    .Select(r => new RoomEntry(r.GetProperty("id").GetInt32(),
                        r.GetProperty("host").GetString() ?? "?")).ToArray();
                Status = Rooms.Length == 0 ? "Нет ожидающих комнат. Создайте свою."
                    : $"Доступно комнат: {Rooms.Length}";
                break;
            case "matches":
                Complete("matches");
                Matches = data.GetProperty("matches").EnumerateArray()
                    .Select(m => new MatchEntry(m.GetProperty("id").GetInt32(), ReadNames(m),
                        m.GetProperty("bot").GetBoolean(), m.GetProperty("spectators").GetInt32())).ToArray();
                Status = $"Активных матчей: {Matches.Length}";
                break;
            case "room_created":
                Complete("room_created");
                RoomId = data.GetProperty("room_id").GetInt32();
                expectedRoom = RoomId;
                Phase = Screen.Waiting;
                Status = "Комната создана.";
                break;
            case "match_start":
                StartMatch(data, false);
                break;
            case "spectate_start":
                StartMatch(data, true);
                break;
            case "state":
                HandleSnapshot(data, e.FromUdp);
                break;
            case "chat":
                HandleChat(data);
                break;
            case "match_end":
                HandleMatchEnd(data);
                break;
            case "left_room":
                Complete("left_room");
                ClearRoom();
                // При сдаче уже отображается результат; left_room его не скрывает.
                if (Phase != Screen.Result)
                {
                    You = -1;
                    Phase = Screen.Lobby;
                    Status = "Вы вышли из комнаты.";
                    RefreshLobby();
                }
                break;
            case "scores":
                Complete("scores");
                Scores = data.GetProperty("scores").EnumerateArray()
                    .Select(s => new ScoreEntry(s.GetProperty("name").GetString() ?? "?",
                        s.GetProperty("wins").GetInt32())).ToArray();
                Status = "Рейтинг обновлён.";
                break;
            case "achievements":
                Complete("achievements");
                Achievements = data.GetProperty("unlocked").EnumerateArray()
                    .Select(a => a.GetString() ?? "").Where(a => a.Length != 0)
                    .Distinct(StringComparer.Ordinal).ToArray();
                Status = "Достижения обновлены.";
                break;
            case "udp_offer":
                HandleUdpOffer(data);
                break;
            case "udp_ready":
                HandleUdpReady(data);
                break;
            case "udp_disabled":
                if (Pending != "udp_disabled") break;
                Complete("udp_disabled");
                Udp = UdpMode.Disabled;
                UdpStatus = "Снимки: TCP/TLS.";
                break;
            case "udp_failed":
                if (Udp is UdpMode.Binding or UdpMode.Ready) Fallback(e.Message);
                break;
            case "error":
                HandleError(data);
                break;
            default:
                throw new InvalidDataException("Неизвестный тип сообщения: " + e.Type);
        }
        ContinueRequests();
    }

    private static string[] ReadNames(JsonElement data)
    {
        string[] names = data.GetProperty("names").EnumerateArray()
            .Select(n => n.GetString() ?? "?").ToArray();
        if (names.Length != 2) throw new InvalidDataException("Ожидалось два имени.");
        return names;
    }

    private void StartMatch(JsonElement data, bool spectating)
    {
        int id = data.GetProperty("room_id").GetInt32();
        // match_start может прийти асинхронно автору комнаты.
        if (spectating && Pending != "spectate_start")
            throw new InvalidDataException("Неожиданный spectate_start.");
        if (!spectating && Phase != Screen.Waiting && Pending != "match_start")
            throw new InvalidDataException("Неожиданный match_start.");
        if (expectedRoom is int expected && expected != id)
            throw new InvalidDataException("Сервер сообщил другой номер комнаты.");
        Complete(spectating ? "spectate_start" : "match_start");
        RoomId = id;
        You = spectating ? -1 : data.GetProperty("you").GetInt32();
        IsBot = data.GetProperty("bot").GetBoolean();
        Names = ReadNames(data);
        if (!spectating && (You is < 0 or > 1))
            throw new InvalidDataException("Некорректный индекс игрока.");
        if (spectating) Chat = Array.Empty<ChatEntry>();
        ResetInput();
        World = null;
        Result = null;
        Phase = spectating ? Screen.Spectator : Screen.Match;
        expectedRoom = null;
        ResetUdpRoomWatch();
        if (earlySnapshots.TryGetValue(id, out var first))
        {
            World = first.State;
            if (first.Udp) ObserveUdp(first.State.Tick);
        }
        earlySnapshots.Clear();
        Status = spectating ? $"Вы наблюдаете матч №{RoomId}." :
            IsBot ? $"Матч №{RoomId} с ботом." : $"Матч №{RoomId}. Вы — игрок {You}.";
    }

    private void HandleSnapshot(JsonElement data, bool fromUdp)
    {
        if (fromUdp && Udp != UdpMode.Ready) return;
        GameState snapshot;
        try { snapshot = GameState.Parse(data); }
        catch (Exception ex) when (fromUdp && (ex is JsonException or InvalidDataException or
            InvalidOperationException or KeyNotFoundException or FormatException or OverflowException))
        { return; }
        if (finishedRooms.Contains(snapshot.RoomId) ||
            (roomTickFloor.TryGetValue(snapshot.RoomId, out long floor) && snapshot.Tick <= floor)) return;
        if (InMatch && snapshot.RoomId == RoomId)
        {
            if (fromUdp) ObserveUdp(snapshot.Tick);
            // Одна шкала tick для обоих транспортов. Уже применённое состояние не откатывается.
            if (World == null || snapshot.Tick > World.Tick) World = snapshot;
            return;
        }
        // UDP и TCP могут обгонять друг друга при старте. Храним только несколько
        // кандидатов на текущий запрошенный матч, никогда не рисуем их до match_start.
        bool expecting = Phase == Screen.Waiting && snapshot.RoomId == RoomId ||
            Phase == Screen.Lobby && (Pending is "match_start" or "spectate_start" or "room_created")
                && (expectedRoom == null || expectedRoom.Value == snapshot.RoomId);
        if (!expecting) return;
        if (earlySnapshots.TryGetValue(snapshot.RoomId, out var old))
        {
            if (snapshot.Tick > old.State.Tick)
                earlySnapshots[snapshot.RoomId] = (snapshot, fromUdp);
        }
        else if (earlySnapshots.Count < 4)
            earlySnapshots.Add(snapshot.RoomId, (snapshot, fromUdp));
    }

    private void HandleChat(JsonElement data)
    {
        int id = data.GetProperty("room_id").GetInt32();
        string from = data.GetProperty("from").GetString() ?? "?";
        string text = data.GetProperty("message").GetString() ?? "";
        if (Pending == "chat" && id == pendingChatRoom &&
            from == PlayerName && text == pendingChat)
        {
            Complete("chat");
            pendingChat = null;
        }
        if (!InRoom || id != RoomId) return;
        Chat = Chat.Append(new ChatEntry(from, text)).TakeLast(200).ToArray();
    }

    private void HandleMatchEnd(JsonElement data)
    {
        int id = data.GetProperty("room_id").GetInt32();
        if (!InMatch || id != RoomId) return;
        int winner = data.GetProperty("winner").GetInt32();
        if (winner is < -1 or > 1) throw new InvalidDataException("Некорректный победитель.");
        Result = new MatchResult(id, winner, data.GetProperty("reason").GetString() ?? "",
            data.GetProperty("score_saved").GetBoolean(), Phase == Screen.Spectator);
        finishedRooms.Add(id);
        ClearRoom();
        Phase = Screen.Result;
        Status = "Матч завершён.";
    }

    private void HandleError(JsonElement data)
    {
        string code = data.GetProperty("code").GetString() ?? "";
        string message = data.GetProperty("message").GetString() ?? "";
        if (Phase == Screen.Connecting)
        {
            requestedPassword = "";
            throw new InvalidDataException($"{message} ({code})");
        }
        if (Pending is "udp_offer" or "udp_disabled")
        {
            string pending = Pending;
            Pending = null;
            if (pending == "udp_offer") Fallback("UDP: " + code);
            else
                throw new IOException("Сервер отклонил udp_disable. Переподключитесь: " + code);
        }
        else if (!(code == "invalid_state" && (Pending is "scores" or "rooms" or "matches" or "achievements")))
        {
            Pending = null;
            pendingChat = null;
            expectedRoom = null;
            earlySnapshots.Clear();
            refreshQueue.Clear();
        }
        Status = $"Ошибка: {message} ({code})";
    }
}
