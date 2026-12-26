using SpaceInvadersClient.Game;
using SpaceInvadersClient.Network;
using SpaceInvadersClient.Protocol;
using SpaceInvadersClient.Session;
using Screen = SpaceInvadersClient.Session.Screen;

namespace SpaceInvadersClient.UI;

public sealed partial class MainForm : Form, IMessageFilter
{
    private NetworkClient? network;
    private readonly ClientSession session;
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 30 };

    public MainForm()
    {
        Text = "Space Invaders 1v1 — Orbital Duel / v2";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1220, 800);
        MinimumSize = new Size(920, 680);
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Color.White;
        session = new ClientSession(packet => network?.Send(packet) == true,
            (generation, id, key, port) => (network ?? throw new IOException("Нет соединения."))
                .StartUdp(generation, id, key, port),
            generation => network?.MarkUdpReady(generation), () => network?.StopUdp());
        BuildInterface();
        RenderSession();
        timer.Tick += (_, _) => ProcessNetwork();
        timer.Start();
        Application.AddMessageFilter(this);
        Deactivate += (_, _) => RunAction(session.StopInput);
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized)
                RunAction(session.StopInput);
        };
    }

    private void RunAction(Action action)
    {
        try { action(); RenderSession(); }
        catch (Exception ex) { ResetConnection(ex.Message); }
    }

    private void ConnectToServer(bool register)
    {
        string host = hostBox.Text.Trim();
        string name = nameBox.Text.Trim();
        string password = passwordBox.Text;
        if (string.IsNullOrWhiteSpace(host))
        { ResetConnection("Введите IPv4-адрес или имя сервера."); return; }
        if (!int.TryParse(portBox.Text, out int port) || port is < 1 or > 65535)
        { ResetConnection("Порт должен быть от 1 до 65535."); return; }
        if (!ClientMessages.ValidName(name))
        { ResetConnection("Имя: 1–24 латинские буквы, цифры или _."); return; }
        if (!ClientMessages.ValidPassword(password))
        { ResetConnection("Пароль: 8–128 байт UTF-8 без NUL."); return; }
        string tlsName = tlsNameBox.Text.Trim();
        if (tlsName.Length == 0) tlsName = host;
        string? trustPath = certBox.Text.Length == 0 ? null : certBox.Text;
        network = new NetworkClient();
        session.Begin(name, password, register);
        passwordBox.Clear();
        _ = network.Start(host, port, new TlsSettings(tlsName, trustPath));
    }

    private void ChooseCertificate()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Публичный доверенный сертификат сервера или CA",
            Filter = "Сертификаты (*.cer;*.crt;*.pem)|*.cer;*.crt;*.pem|Все файлы|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) certBox.Text = dialog.FileName;
    }

    private void ProcessNetwork()
    {
        NetworkClient? active = network;
        if (active == null) return;
        try
        {
            int processed = 0;
            while (processed++ < 250 && active.Events.TryDequeue(out NetworkEvent? e))
            {
                if (network != active) return;
                if (e.Type == "disconnected") { ResetConnection(e.Message); return; }
                session.Handle(e);
            }
            session.Poll();
            RenderSession();
        }
        catch (Exception ex) { ResetConnection("Ошибка: " + ex.Message); }
    }

    private void JoinRoom()
    {
        if (roomList.SelectedItems.Count == 1)
            session.JoinRoom((int)roomList.SelectedItems[0].Tag!);
    }
    private void Spectate()
    {
        if (matchList.SelectedItems.Count == 1)
            session.Spectate((int)matchList.SelectedItems[0].Tag!);
    }
    private void SendChat()
    {
        if (session.SendChat(chatInput.Text)) chatInput.Clear();
    }
    private void SurrenderOrLeave()
    {
        if (session.Phase == Screen.Spectator) { session.LeaveRoom(); return; }
        if (MessageBox.Show("Покинуть матч? Сопернику будет засчитана победа.",
            "Сдача матча", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes
            && session.Phase == Screen.Match)
            session.LeaveRoom();
    }

    private void DisconnectManually()
    {
        if (session.Phase == Screen.Match &&
            MessageBox.Show("Отключение во время матча приведёт к поражению.",
            "Отключение", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
            return;
        ResetConnection("Вы отключились от сервера.");
    }

    private void ResetConnection(string message)
    {
        NetworkClient? old = network;
        network = null;
        old?.Dispose();
        passwordBox.Clear();
        session.Reset(message);
        RenderSession();
    }

    // Перехватываем полное состояние ввода только у игрока, не в поле чата.
    public bool PreFilterMessage(ref Message m)
    {
        if (session.Phase != Screen.Match || Form.ActiveForm != this ||
            chatInput.Focused || session.Pending == "left_room" || m.Msg is not (0x0100 or 0x0101)) return false;
        ControlKey? key = ((Keys)m.WParam.ToInt32()) switch
        {
            Keys.Left => ControlKey.Left, Keys.Right => ControlKey.Right,
            Keys.A => ControlKey.A, Keys.D => ControlKey.D, Keys.Space => ControlKey.Fire,
            _ => null
        };
        if (key == null) return false;
        bool down = m.Msg == 0x0100;
        RunAction(() => session.SetKey(key.Value, down));
        return true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        timer.Dispose();
        Application.RemoveMessageFilter(this);
        network?.Dispose();
        base.OnFormClosed(e);
    }
}
