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
        Text = "Space Invaders 1v1 — Orbital Duel";
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(1160, 790);
        MinimumSize = new Size(900, 650);
        Font = new Font("Segoe UI", 10);
        BackColor = Background;
        ForeColor = Color.White;
        session = new ClientSession(packet => network?.Send(packet) == true);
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

    private void ConnectToServer()
    {
        string host = hostBox.Text.Trim();
        string name = nameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        { ResetConnection("Введите адрес сервера."); return; }
        if (!int.TryParse(portBox.Text, out int port) || port is < 1 or > 65535)
        { ResetConnection("Порт должен быть от 1 до 65535."); return; }
        if (!ClientMessages.ValidName(name))
        { ResetConnection("Имя: 1–24 латинские буквы, цифры или _."); return; }
        network = new NetworkClient();
        session.Begin(name);
        _ = network.Start(host, port);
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
            if (session.TimedOut)
            {
                ResetConnection("Сервер не ответил вовремя. Команда: " + session.Pending);
                return;
            }
            RenderSession();
        }
        catch (Exception ex) { ResetConnection("Ошибка протокола: " + ex.Message); }
    }

    private void JoinRoom()
    {
        if (roomList.SelectedItems.Count == 1)
            session.JoinRoom((int)roomList.SelectedItems[0].Tag!);
    }

    private void Surrender()
    {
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
        session.Reset(message);
        RenderSession();
    }

    // IMessageFilter перехватывает стрелки и пробел даже при фокусе на кнопке.
    public bool PreFilterMessage(ref Message m)
    {
        if (session.Phase != Screen.Match || Form.ActiveForm != this ||
            session.Pending == "left_room" || m.Msg is not (0x0100 or 0x0101)) return false;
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
