namespace SpaceInvadersClient.UI;

// Внешний вид и создание всех элементов, без разбора сетевых сообщений.
public sealed partial class MainForm
{
    private static readonly Color Background = Color.FromArgb(13, 19, 31);
    private static readonly Color Surface = Color.FromArgb(25, 35, 51);
    private static readonly Color Muted = Color.FromArgb(164, 180, 203);
    private readonly Panel content = new();
    private readonly Panel scorePanel = new();
    private readonly Label status = new(), userLabel = new(), waitingLabel = new(),
        matchLabel = new(), resultLabel = new();
    private readonly TextBox hostBox = new(), portBox = new(), nameBox = new();
    private readonly ListView roomList = new(), scoreList = new();
    private readonly GameCanvas canvas = new();
    private Button connectButton = null!, disconnectButton = null!, refreshButton = null!,
        createButton = null!, joinButton = null!, scoreButton = null!, leaveButton = null!,
        surrenderButton = null!, lobbyButton = null!;
    private Control connectionScreen = null!, lobbyScreen = null!, waitingScreen = null!,
        matchScreen = null!, resultScreen = null!;
    private TableLayoutPanel body = null!;

    private Button MakeButton(string text, Action action, bool primary = false)
    {
        var b = new Button
        {
            Text = text, AutoSize = true, MinimumSize = new Size(110, 38),
            FlatStyle = FlatStyle.Flat, BackColor = primary ? Color.FromArgb(55, 119, 210)
                : Color.FromArgb(39, 53, 74),
            ForeColor = Color.White, Margin = new Padding(0, 3, 10, 3), Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderSize = 0;
        b.Click += (_, _) => RunAction(action);
        return b;
    }
    private static Label MakeLabel(string text, int size = 11, bool bold = false) => new()
    {
        Text = text, AutoSize = true, ForeColor = Color.White,
        Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
        Margin = new Padding(0, 8, 0, 8)
    };
    private static FlowLayoutPanel VerticalPanel() => new()
    {
        Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
        AutoScroll = true, Padding = new Padding(24)
    };
    private static FlowLayoutPanel ButtonRow() => new()
    {
        Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true
    };
    private static TableLayoutPanel Rows(params float[] heights)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = heights.Length };
        foreach (float height in heights)
            panel.RowStyles.Add(new RowStyle(height == -1 ? SizeType.Percent : SizeType.Absolute,
                height == -1 ? 100 : height));
        return panel;
    }
    private static void StyleList(ListView list)
    {
        list.Dock = DockStyle.Fill;
        list.View = View.Details;
        list.FullRowSelect = true;
        list.MultiSelect = false;
        list.HideSelection = false;
        list.BackColor = Surface;
        list.ForeColor = Color.White;
        list.BorderStyle = BorderStyle.FixedSingle;
    }
    private static void StyleTextBox(TextBox box, string text)
    {
        box.Text = text; box.Width = 320; box.BackColor = Surface; box.ForeColor = Color.White;
        box.Font = new Font("Segoe UI", 12); box.BorderStyle = BorderStyle.FixedSingle;
        box.Margin = new Padding(0, 0, 0, 14);
    }

    private void BuildInterface()
    {
        var root = Rows(72, -1, 42);
        root.BackColor = Background;
        Controls.Add(root);
        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(20, 10, 10, 10),
            ColumnCount = 3, RowCount = 1, BackColor = Surface
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(MakeLabel("ORBITAL DUEL  /  SPACE INVADERS 1V1", 16, true), 0, 0);
        userLabel.AutoSize = true; userLabel.ForeColor = Muted;
        userLabel.Margin = new Padding(4, 12, 14, 0);
        header.Controls.Add(userLabel, 1, 0);
        disconnectButton = MakeButton("Отключиться", DisconnectManually);
        header.Controls.Add(disconnectButton, 2, 0);
        root.Controls.Add(header, 0, 0);
        body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
        content.Dock = scorePanel.Dock = DockStyle.Fill;
        body.Controls.Add(content, 0, 0);
        body.Controls.Add(scorePanel, 1, 0);
        root.Controls.Add(body, 0, 1);
        status.Dock = DockStyle.Fill; status.Padding = new Padding(18, 8, 8, 0);
        status.ForeColor = Muted; status.BackColor = Surface;
        root.Controls.Add(status, 0, 2);

        connectionScreen = BuildConnection();
        lobbyScreen = BuildLobby();
        waitingScreen = BuildWaiting();
        matchScreen = BuildMatch();
        resultScreen = BuildResult();
        BuildScores();
    }

    private Control BuildConnection()
    {
        var panel = VerticalPanel();
        panel.Controls.Add(MakeLabel("Подключение к серверу", 23, true));
        panel.Controls.Add(MakeLabel("IP-адрес или имя сервера"));
        StyleTextBox(hostBox, "127.0.0.1"); panel.Controls.Add(hostBox);
        panel.Controls.Add(MakeLabel("TCP-порт"));
        StyleTextBox(portBox, "7777"); panel.Controls.Add(portBox);
        panel.Controls.Add(MakeLabel("Имя игрока"));
        StyleTextBox(nameBox, ""); nameBox.MaxLength = 24; panel.Controls.Add(nameBox);
        var note = MakeLabel("Допускаются латинские буквы, цифры и _.");
        note.ForeColor = Muted; panel.Controls.Add(note);
        connectButton = MakeButton("Подключиться", ConnectToServer, true);
        panel.Controls.Add(connectButton);
        return panel;
    }
    private Control BuildLobby()
    {
        var panel = Rows(55, 48, 30, -1, 52);
        panel.Padding = new Padding(20);
        panel.Controls.Add(MakeLabel("Лобби", 23, true), 0, 0);
        var actions = ButtonRow();
        createButton = MakeButton("Создать комнату", session.CreateRoom, true);
        refreshButton = MakeButton("Обновить список", session.RefreshRooms);
        actions.Controls.Add(createButton); actions.Controls.Add(refreshButton);
        panel.Controls.Add(actions, 0, 1);
        panel.Controls.Add(MakeLabel("Ожидающие комнаты"), 0, 2);
        StyleList(roomList);
        roomList.Columns.Add("ID комнаты", 125);
        roomList.Columns.Add("Создатель", 260);
        roomList.Columns.Add("Игроки", 100);
        roomList.SelectedIndexChanged += (_, _) => UpdateControls();
        roomList.DoubleClick += (_, _) => RunAction(JoinRoom);
        panel.Controls.Add(roomList, 0, 3);
        var bottom = ButtonRow();
        joinButton = MakeButton("Войти в комнату", JoinRoom, true);
        bottom.Controls.Add(joinButton);
        panel.Controls.Add(bottom, 0, 4);
        return panel;
    }
    private Control BuildWaiting()
    {
        var panel = VerticalPanel();
        panel.Controls.Add(MakeLabel("Ожидание соперника", 23, true));
        waitingLabel.AutoSize = true; waitingLabel.ForeColor = Muted;
        panel.Controls.Add(waitingLabel);
        panel.Controls.Add(MakeLabel("Матч начнётся автоматически, когда войдёт второй игрок."));
        leaveButton = MakeButton("Покинуть комнату", session.LeaveRoom);
        panel.Controls.Add(leaveButton);
        return panel;
    }
    private Control BuildMatch()
    {
        var panel = Rows(42, -1, 48);
        panel.Padding = new Padding(10);
        matchLabel.Dock = DockStyle.Fill;
        matchLabel.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        matchLabel.TextAlign = ContentAlignment.MiddleCenter;
        panel.Controls.Add(matchLabel, 0, 0);
        panel.Controls.Add(canvas, 0, 1);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottom.Controls.Add(MakeLabel("← → / A D — движение     Пробел — огонь"), 0, 0);
        surrenderButton = MakeButton("Сдаться", Surrender);
        bottom.Controls.Add(surrenderButton, 1, 0);
        panel.Controls.Add(bottom, 0, 2);
        return panel;
    }
    private Control BuildResult()
    {
        var panel = VerticalPanel();
        panel.Controls.Add(MakeLabel("Результат матча", 23, true));
        resultLabel.AutoSize = true; resultLabel.MaximumSize = new Size(680, 0);
        resultLabel.Font = new Font("Segoe UI", 15);
        panel.Controls.Add(resultLabel);
        lobbyButton = MakeButton("Вернуться в лобби", session.ReturnToLobby, true);
        panel.Controls.Add(lobbyButton);
        return panel;
    }
    private void BuildScores()
    {
        scorePanel.BackColor = Surface;
        var table = Rows(48, 45, -1);
        table.Padding = new Padding(12);
        table.Controls.Add(MakeLabel("Топ-10 игроков", 16, true), 0, 0);
        scoreButton = MakeButton("Обновить рейтинг", session.RefreshScores);
        table.Controls.Add(scoreButton, 0, 1);
        StyleList(scoreList);
        scoreList.Columns.Add("#", 30); scoreList.Columns.Add("Игрок", 116);
        scoreList.Columns.Add("Побед", 65);
        table.Controls.Add(scoreList, 0, 2);
        scorePanel.Controls.Add(table);
    }
}
