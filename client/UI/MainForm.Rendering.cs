using SpaceInvadersClient.Game;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.UI;

public sealed partial class MainForm
{
    private Screen? renderedPhase;
    private RoomEntry[]? renderedRooms;
    private MatchEntry[]? renderedMatches;
    private ScoreEntry[]? renderedScores;
    private string[]? renderedAchievements;
    private ChatEntry[]? renderedChat;
    private GameState? renderedWorld;
    private MatchResult? renderedResult;
    private static readonly (string Code, string Title)[] achievementTitles =
    {
        ("first_win", "Первая победа"),
        ("five_wins", "Пять побед"),
        ("beat_bot", "Победа над ботом"),
        ("ten_matches", "Десять матчей")
    };

    private void RenderSession()
    {
        if (renderedPhase != session.Phase)
        {
            renderedPhase = session.Phase;
            Control next = session.Phase switch
            {
                Screen.Connection or Screen.Connecting => connectionScreen,
                Screen.Lobby => lobbyScreen,
                Screen.Waiting => waitingScreen,
                Screen.Match or Screen.Spectator => matchScreen,
                Screen.Result => resultScreen,
                _ => connectionScreen
            };
            content.Controls.Clear();
            next.Dock = DockStyle.Fill;
            content.Controls.Add(next);
            if (session.Phase == Screen.Waiting) waitingLabel.Text = "Комната №" + session.RoomId;
            if (session.InRoom) sideTabs.SelectedTab = chatTab;
            else chatInput.Clear();
        }

        if (renderedRooms != session.Rooms)
        {
            renderedRooms = session.Rooms;
            int? selected = roomList.SelectedItems.Count == 1
                ? (int?)roomList.SelectedItems[0].Tag : null;
            roomList.BeginUpdate(); roomList.Items.Clear();
            foreach (RoomEntry room in session.Rooms)
            {
                var item = new ListViewItem(room.Id.ToString()) { Tag = room.Id };
                item.SubItems.Add(room.Host); item.SubItems.Add("1 / 2");
                roomList.Items.Add(item);
                if (selected == room.Id) item.Selected = true;
            }
            roomList.EndUpdate();
        }
        if (renderedMatches != session.Matches)
        {
            renderedMatches = session.Matches;
            int? selected = matchList.SelectedItems.Count == 1 ? (int?)matchList.SelectedItems[0].Tag : null;
            matchList.BeginUpdate(); matchList.Items.Clear();
            foreach (MatchEntry match in session.Matches)
            {
                var item = new ListViewItem(match.Id.ToString()) { Tag = match.Id };
                item.SubItems.Add(string.Join(" vs ", match.Names));
                item.SubItems.Add(match.Bot ? "Бот" : "1v1");
                item.SubItems.Add(match.Spectators + " / 32");
                matchList.Items.Add(item);
                if (selected == match.Id) item.Selected = true;
            }
            matchList.EndUpdate();
        }
        if (renderedScores != session.Scores)
        {
            renderedScores = session.Scores;
            scoreList.BeginUpdate(); scoreList.Items.Clear();
            int rank = 1;
            foreach (ScoreEntry score in session.Scores)
            {
                var item = new ListViewItem((rank++).ToString());
                item.SubItems.Add(score.Name); item.SubItems.Add(score.Wins.ToString());
                scoreList.Items.Add(item);
            }
            scoreList.EndUpdate();
        }
        if (renderedAchievements != session.Achievements)
        {
            renderedAchievements = session.Achievements;
            achievementList.BeginUpdate(); achievementList.Items.Clear();
            foreach (var achievement in achievementTitles)
            {
                bool unlocked = session.Achievements.Contains(achievement.Code);
                var item = new ListViewItem(achievement.Title);
                item.SubItems.Add(unlocked ? "Получено" : "Закрыто");
                item.ForeColor = unlocked ? Color.FromArgb(100, 220, 170) : Muted;
                achievementList.Items.Add(item);
            }
            achievementList.EndUpdate();
        }
        if (renderedChat != session.Chat)
        {
            renderedChat = session.Chat;
            chatHistory.Text = string.Join(Environment.NewLine,
                session.Chat.Select(c => c.From + ": " + c.Message));
            chatHistory.SelectionStart = chatHistory.TextLength;
            chatHistory.ScrollToCaret();
        }
        if (renderedWorld != session.World)
        {
            renderedWorld = session.World;
            canvas.State = session.World;
            canvas.You = session.You;
            canvas.Invalidate();
        }
        if (session.InMatch)
        {
            int first = session.You < 0 ? 0 : session.You, second = 1 - first;
            canvas.You = session.You;
            string firstLives = session.World?.Players[first].Lives.ToString() ?? "—";
            string secondLives = session.World?.Players[second].Lives.ToString() ?? "—";
            string me = session.You < 0 ? "" : " (вы)";
            matchLabel.Text = $"{session.Names[first]}{me}: {firstLives} ж.  |  {session.Names[second]}: {secondLives} ж.";
            controlsHint.Text = session.Phase == Screen.Spectator
                ? "Режим зрителя — управление недоступно"
                : "← → / A D — движение     Пробел — огонь";
            surrenderButton.Text = session.Phase == Screen.Spectator ? "Выйти из просмотра" : "Сдаться";
        }
        if (renderedResult != session.Result)
        {
            renderedResult = session.Result;
            if (session.Result is { } result)
            {
                string text = result.Winner == -1 ? "Ничья" :
                    result.WasSpectator ? "Матч завершён" :
                    result.Winner == session.You ? "Вы победили!" : "Вы проиграли";
                if (result.Winner != -1) text += "\nПобедитель: " + session.Names[result.Winner];
                text += "\n\n" + (result.Reason switch
                {
                    "destroyed" => "Закончились жизни игрока.",
                    "forfeit" => "Один из игроков сдался.",
                    "disconnect" => "Один из игроков отключился.",
                    _ => result.Reason
                });
                if (!result.ScoreSaved) text += "\nСерверу не удалось сохранить результат.";
                resultLabel.Text = text;
                resultLabel.ForeColor = result.WasSpectator || result.Winner == -1 ? Color.White :
                    result.Winner == session.You ? Color.FromArgb(100, 220, 170) : Color.FromArgb(255, 115, 145);
            }
        }
        status.Text = session.Status;
        udpLabel.Text = session.UdpStatus;
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (scoreButton == null || chatButton == null || lobbyButton == null) return;
        bool logged = session.LoggedIn, busy = session.Busy;
        float width = logged ? 330 : 0;
        if (body.ColumnStyles[1].Width != width) body.ColumnStyles[1].Width = width;
        scorePanel.Visible = logged;
        userLabel.Text = logged ? "Вы: " + session.PlayerName : "";
        scoreButton.Enabled = achievementButton.Enabled = logged && !busy;
        disconnectButton.Enabled = network != null;
        bool connect = session.Phase == Screen.Connection;
        connectButton.Enabled = registerButton.Enabled = hostBox.Enabled = portBox.Enabled = nameBox.Enabled =
            passwordBox.Enabled = tlsNameBox.Enabled = chooseCertButton.Enabled = clearCertButton.Enabled = connect;
        createButton.Enabled = botButton.Enabled = refreshButton.Enabled = session.Phase == Screen.Lobby && !busy;
        joinButton.Enabled = session.Phase == Screen.Lobby && !busy && lobbyTabs.SelectedTab == roomsTab &&
            roomList.SelectedItems.Count == 1;
        spectateButton.Enabled = session.Phase == Screen.Lobby && !busy && lobbyTabs.SelectedTab == matchesTab &&
            matchList.SelectedItems.Count == 1;
        leaveButton.Enabled = session.Phase == Screen.Waiting && !busy;
        surrenderButton.Enabled = session.InMatch && !busy;
        lobbyButton.Enabled = session.Phase == Screen.Result && !busy;
        // Не блокируем поле ввода чата из-за временного запроса; блокируется только отправка.
        chatInput.Enabled = session.InRoom;
        chatButton.Enabled = session.InRoom && !busy;
        chatHint.Text = session.InRoom ? "До 500 байт UTF-8, не более 5 сообщений за 10 с."
            : "Чат доступен только в комнате.";
        udpEnableButton.Text = session.Udp == UdpMode.Ready ? "Перепривязать UDP" : "Включить UDP";
        udpEnableButton.Enabled = logged && !busy && (session.Udp is UdpMode.Disabled or UdpMode.Ready);
        udpDisableButton.Enabled = logged && (session.Udp is UdpMode.Requesting or UdpMode.Binding or UdpMode.Ready);
    }
}
