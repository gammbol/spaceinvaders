namespace SpaceInvadersClient.UI;

// Вид и создание всех элементов, без разбора сетевых сообщений.
public sealed partial class MainForm
{
    private static readonly Color Background = Color.FromArgb(13, 19, 31);
    private static readonly Color Surface = Color.FromArgb(25, 35, 51);
    private static readonly Color Muted = Color.FromArgb(164, 180, 203);
    private readonly Panel content = new();
    private readonly Panel scorePanel = new();
    private readonly Label status = new(), userLabel = new(), waitingLabel = new(),
        matchLabel = new(), resultLabel = new(), controlsHint = new(), udpLabel = new(), chatHint = new();
    private readonly TextBox hostBox = new(), portBox = new(), nameBox = new(),
        passwordBox = new(), tlsNameBox = new(), certBox = new(), chatInput = new();
    private readonly ListView roomList = new(), matchList = new(), scoreList = new(), achievementList = new();
    private readonly RichTextBox chatHistory = new();
    private readonly TabControl lobbyTabs = new(), sideTabs = new();
    private TabPage roomsTab = null!, matchesTab = null!, chatTab = null!;
    private readonly GameCanvas canvas = new();
    private Button connectButton = null!, registerButton = null!, chooseCertButton = null!, clearCertButton = null!,
        disconnectButton = null!, refreshButton = null!, createButton = null!, botButton = null!,
        joinButton = null!, spectateButton = null!, scoreButton = null!, achievementButton = null!,
        leaveButton = null!, surrenderButton = null!, lobbyButton = null!, chatButton = null!,
        udpEnableButton = null!, udpDisableButton = null!;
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
        box.Margin = new Padding(0, 0, 0, 10);
    }
    private static TabPage Page(string title) => new(title) { BackColor = Background, ForeColor = Color.White, Padding = new Padding(6) };

    private void BuildInterface()
    {
        var root = Rows(72, -1, 50);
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
        BuildSidebar();
    }

    private Control BuildConnection()
    {
        // Два столбца: учётные данные и проверка сертификата.
        var outer = Rows(64, -1);
        outer.Padding = new Padding(20);
        outer.Controls.Add(MakeLabel("Подключение к серверу", 23, true), 0, 0);
        var cols = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        cols.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        outer.Controls.Add(cols, 0, 1);
        var left = VerticalPanel();
        left.Controls.Add(MakeLabel("Адрес (IPv4 или DNS)"));
        StyleTextBox(hostBox, "127.0.0.1"); left.Controls.Add(hostBox);
        left.Controls.Add(MakeLabel("TCP-порт"));
        StyleTextBox(portBox, "7777"); left.Controls.Add(portBox);
        left.Controls.Add(MakeLabel("Имя игрока"));
        StyleTextBox(nameBox, ""); nameBox.MaxLength = 24; left.Controls.Add(nameBox);
        left.Controls.Add(MakeLabel("Пароль (8–128 байт UTF-8)"));
        StyleTextBox(passwordBox, ""); passwordBox.UseSystemPasswordChar = true;
        passwordBox.MaxLength = 128; left.Controls.Add(passwordBox);
        connectButton = MakeButton("Войти", () => ConnectToServer(false), true);
        registerButton = MakeButton("Регистрация + вход", () => ConnectToServer(true));
        left.Controls.Add(connectButton); left.Controls.Add(registerButton);
        cols.Controls.Add(left, 0, 0);
        var right = VerticalPanel();
        right.Controls.Add(MakeLabel("Защита TLS 1.2+", 16, true));
        right.Controls.Add(MakeLabel("Имя из сертификата (если отличается от адреса)"));
        StyleTextBox(tlsNameBox, ""); right.Controls.Add(tlsNameBox);
        var tlsNote = MakeLabel("Пустое поле: проверяем имя по введённому адресу.");
        tlsNote.MaximumSize = new Size(345, 0); tlsNote.ForeColor = Muted; right.Controls.Add(tlsNote);
        right.Controls.Add(MakeLabel("Доверенный сертификат / CA"));
        StyleTextBox(certBox, ""); certBox.ReadOnly = true; right.Controls.Add(certBox);
        chooseCertButton = MakeButton("Выбрать .cer / .crt / .pem", ChooseCertificate);
        clearCertButton = MakeButton("Системное доверие", () => certBox.Clear());
        right.Controls.Add(chooseCertButton); right.Controls.Add(clearCertButton);
        var note = MakeLabel("Для самоподписанного сертификата выберите публичный сертификат, полученный у разработчика сервера. Не отключайте проверку TLS.");
        note.MaximumSize = new Size(345, 0); note.ForeColor = Muted; right.Controls.Add(note);
        cols.Controls.Add(right, 1, 0);
        return outer;
    }
    private Control BuildLobby()
    {
        var panel = Rows(55, 48, -1, 52);
        panel.Padding = new Padding(20);
        panel.Controls.Add(MakeLabel("Лобби", 23, true), 0, 0);
        var actions = ButtonRow();
        createButton = MakeButton("Создать комнату", session.CreateRoom, true);
        botButton = MakeButton("Играть с ботом", session.PlayBot);
        refreshButton = MakeButton("Обновить лобби", session.RefreshLobby);
        actions.Controls.Add(createButton); actions.Controls.Add(botButton); actions.Controls.Add(refreshButton);
        panel.Controls.Add(actions, 0, 1);
        lobbyTabs.Dock = DockStyle.Fill;
        roomsTab = Page("Ожидающие комнаты");
        matchesTab = Page("Активные матчи");
        StyleList(roomList); roomList.Columns.Add("ID", 75); roomList.Columns.Add("Создатель", 235);
        roomList.Columns.Add("Игроки", 95);
        roomList.SelectedIndexChanged += (_, _) => UpdateControls();
        roomList.DoubleClick += (_, _) => RunAction(JoinRoom);
        roomsTab.Controls.Add(roomList);
        StyleList(matchList);
        matchList.Columns.Add("ID", 60); matchList.Columns.Add("Игроки", 220);
        matchList.Columns.Add("Режим", 90); matchList.Columns.Add("Зрители", 75);
        matchList.SelectedIndexChanged += (_, _) => UpdateControls();
        matchList.DoubleClick += (_, _) => RunAction(Spectate);
        matchesTab.Controls.Add(matchList);
        lobbyTabs.TabPages.Add(roomsTab); lobbyTabs.TabPages.Add(matchesTab);
        lobbyTabs.SelectedIndexChanged += (_, _) => UpdateControls();
        panel.Controls.Add(lobbyTabs, 0, 2);
        var bottom = ButtonRow();
        joinButton = MakeButton("Войти в комнату", JoinRoom, true);
        spectateButton = MakeButton("Смотреть матч", Spectate, true);
        bottom.Controls.Add(joinButton); bottom.Controls.Add(spectateButton);
        panel.Controls.Add(bottom, 0, 3);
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
        var panel = Rows(46, -1, 48);
        panel.Padding = new Padding(10);
        matchLabel.Dock = DockStyle.Fill;
        matchLabel.Font = new Font("Segoe UI", 12, FontStyle.Bold);
        matchLabel.TextAlign = ContentAlignment.MiddleCenter;
        panel.Controls.Add(matchLabel, 0, 0);
        panel.Controls.Add(canvas, 0, 1);
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        controlsHint.Dock = DockStyle.Fill; controlsHint.TextAlign = ContentAlignment.MiddleLeft;
        bottom.Controls.Add(controlsHint, 0, 0);
        surrenderButton = MakeButton("Сдаться", SurrenderOrLeave);
        bottom.Controls.Add(surrenderButton, 1, 0);
        panel.Controls.Add(bottom, 0, 2);
        return panel;
    }
    private Control BuildResult()
    {
        var panel = VerticalPanel();
        panel.Controls.Add(MakeLabel("Результат матча", 23, true));
        resultLabel.AutoSize = true; resultLabel.MaximumSize = new Size(600, 0);
        resultLabel.Font = new Font("Segoe UI", 15);
        panel.Controls.Add(resultLabel);
        lobbyButton = MakeButton("Вернуться в лобби", session.ReturnToLobby, true);
        panel.Controls.Add(lobbyButton);
        return panel;
    }

    private void BuildSidebar()
    {
        scorePanel.BackColor = Surface;
        var table = Rows(92, -1);
        table.Padding = new Padding(10);
        var transport = Rows(46, 44);
        udpLabel.Dock = DockStyle.Fill; udpLabel.ForeColor = Muted;
        udpLabel.TextAlign = ContentAlignment.MiddleLeft;
        transport.Controls.Add(udpLabel, 0, 0);
        var udpButtons = ButtonRow();
        udpEnableButton = MakeButton("Включить UDP", session.RequestUdp);
        udpDisableButton = MakeButton("Только TCP", session.DisableUdp);
        udpButtons.Controls.Add(udpEnableButton); udpButtons.Controls.Add(udpDisableButton);
        transport.Controls.Add(udpButtons, 0, 1);
        table.Controls.Add(transport, 0, 0);

        sideTabs.Dock = DockStyle.Fill;
        var rank = Page("Рейтинг");
        var rankLayout = Rows(42, -1);
        scoreButton = MakeButton("Обновить рейтинг", session.RefreshScores);
        rankLayout.Controls.Add(scoreButton, 0, 0);
        StyleList(scoreList);
        scoreList.Columns.Add("#", 30); scoreList.Columns.Add("Игрок", 140);
        scoreList.Columns.Add("Побед", 65);
        rankLayout.Controls.Add(scoreList, 0, 1);
        rank.Controls.Add(rankLayout); sideTabs.TabPages.Add(rank);
        var achievements = Page("Награды");
        var achievementLayout = Rows(42, -1);
        achievementButton = MakeButton("Обновить достижения", session.RefreshAchievements);
        achievementLayout.Controls.Add(achievementButton, 0, 0);
        StyleList(achievementList); achievementList.Columns.Add("Достижение", 172);
        achievementList.Columns.Add("Статус", 90);
        achievementLayout.Controls.Add(achievementList, 0, 1);
        achievements.Controls.Add(achievementLayout); sideTabs.TabPages.Add(achievements);

        chatTab = Page("Чат");
        var chatLayout = Rows(-1, 34, 44, 44);
        chatHistory.Dock = DockStyle.Fill; chatHistory.ReadOnly = true;
        chatHistory.BackColor = Surface; chatHistory.ForeColor = Color.White;
        chatHistory.BorderStyle = BorderStyle.FixedSingle;
        chatLayout.Controls.Add(chatHistory, 0, 0);
        StyleTextBox(chatInput, ""); chatInput.Dock = DockStyle.Fill;
        chatInput.Enter += (_, _) => RunAction(session.StopInput);
        chatInput.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            { e.SuppressKeyPress = true; RunAction(SendChat); }
        };
        chatLayout.Controls.Add(chatInput, 0, 1);
        chatButton = MakeButton("Отправить", SendChat, true);
        chatLayout.Controls.Add(chatButton, 0, 2);
        chatHint.Dock = DockStyle.Fill; chatHint.ForeColor = Muted;
        chatLayout.Controls.Add(chatHint, 0, 3);
        chatTab.Controls.Add(chatLayout); sideTabs.TabPages.Add(chatTab);
        table.Controls.Add(sideTabs, 0, 1);
        scorePanel.Controls.Add(table);
    }
}
