using SpaceInvadersClient.Game;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.UI;

// Преобразуем состояние ClientSession в элементы интерфейса.
public sealed partial class MainForm
{
    private Screen? renderedPhase;
    private RoomEntry[]? renderedRooms;
    private ScoreEntry[]? renderedScores;
    private GameState? renderedWorld;
    private MatchResult? renderedResult;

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
                Screen.Match => matchScreen,
                Screen.Result => resultScreen,
                _ => connectionScreen
            };
            content.Controls.Clear();
            next.Dock = DockStyle.Fill;
            content.Controls.Add(next);
            if (session.Phase == Screen.Waiting) waitingLabel.Text = "Комната №" + session.RoomId;
        }

        if (renderedRooms != session.Rooms)
        {
            renderedRooms = session.Rooms;
            int? selected = roomList.SelectedItems.Count == 1
                ? (int?)roomList.SelectedItems[0].Tag : null;
            roomList.BeginUpdate();
            roomList.Items.Clear();
            foreach (RoomEntry room in session.Rooms)
            {
                var item = new ListViewItem(room.Id.ToString()) { Tag = room.Id };
                item.SubItems.Add(room.Host);
                item.SubItems.Add("1 / 2");
                roomList.Items.Add(item);
                if (selected == room.Id) item.Selected = true;
            }
            roomList.EndUpdate();
        }
        if (renderedScores != session.Scores)
        {
            renderedScores = session.Scores;
            scoreList.BeginUpdate();
            scoreList.Items.Clear();
            int rank = 1;
            foreach (ScoreEntry score in session.Scores)
            {
                var item = new ListViewItem((rank++).ToString());
                item.SubItems.Add(score.Name);
                item.SubItems.Add(score.Wins.ToString());
                scoreList.Items.Add(item);
            }
            scoreList.EndUpdate();
        }
        if (renderedWorld != session.World)
        {
            renderedWorld = session.World;
            canvas.State = session.World;
            canvas.You = session.You;
            canvas.Invalidate();
        }
        if (session.Phase == Screen.Match)
        {
            int you = session.You, other = 1 - you;
            string youName = session.Names[you], otherName = session.Names[other];
            canvas.You = you;
            string ownLives = session.World?.Players[you].Lives.ToString() ?? "—";
            string opponentLives = session.World?.Players[other].Lives.ToString() ?? "—";
            matchLabel.Text = $"{youName} (вы): {ownLives} жизни     |     {otherName}: {opponentLives} жизни";
        }
        if (renderedResult != session.Result)
        {
            renderedResult = session.Result;
            if (session.Result is { } result)
            {
                string text = result.Winner == -1 ? "Ничья" :
                    result.Winner == session.You ? "Вы победили!" : "Вы проиграли";
                if (result.Winner != -1) text += "\nПобедитель: " + session.Names[result.Winner];
                text += "\n\n" + (result.Reason switch
                {
                    "destroyed" => "Закончились жизни игрока.",
                    "forfeit" => "Один из игроков сдался.",
                    "disconnect" => "Один из игроков отключился.",
                    _ => result.Reason
                });
                if (!result.ScoreSaved) text += "\nСерверу не удалось сохранить победу в рейтинге.";
                resultLabel.Text = text;
                resultLabel.ForeColor = result.Winner == -1 ? Color.White :
                    result.Winner == session.You ? Color.FromArgb(100, 220, 170) : Color.FromArgb(255, 115, 145);
            }
        }
        status.Text = session.Status;
        UpdateControls();
    }

    private void UpdateControls()
    {
        if (scoreButton == null || joinButton == null || lobbyButton == null) return;
        bool logged = session.LoggedIn, busy = session.Busy;
        float width = logged ? 260 : 0;
        if (body.ColumnStyles[1].Width != width) body.ColumnStyles[1].Width = width;
        scorePanel.Visible = logged;
        userLabel.Text = logged ? "Вы: " + session.PlayerName : "";
        scoreButton.Enabled = logged && !busy;
        disconnectButton.Enabled = network != null;
        connectButton.Enabled = hostBox.Enabled = portBox.Enabled = nameBox.Enabled =
            session.Phase == Screen.Connection;
        createButton.Enabled = refreshButton.Enabled = session.Phase == Screen.Lobby && !busy;
        joinButton.Enabled = session.Phase == Screen.Lobby && !busy && roomList.SelectedItems.Count == 1;
        leaveButton.Enabled = session.Phase == Screen.Waiting && !busy;
        surrenderButton.Enabled = session.Phase == Screen.Match && !busy;
        lobbyButton.Enabled = session.Phase == Screen.Result && !busy;
    }
}
