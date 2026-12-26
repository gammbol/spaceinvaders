using System.Drawing.Drawing2D;
using SpaceInvadersClient.Game;

namespace SpaceInvadersClient.UI;

// Только рисование серверного снимка в системе координат 800 x 600.
public sealed class GameCanvas : Control
{
    public GameState? State { get; set; }
    public int You { get; set; } = -1;
    private static readonly Color Own = Color.FromArgb(100, 177, 255);
    private static readonly Color Enemy = Color.FromArgb(255, 115, 145);

    public GameCanvas()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Color.FromArgb(10, 15, 26);
        Dock = DockStyle.Fill;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = Math.Min(ClientSize.Width / 800f, ClientSize.Height / 600f);
        if (scale <= 0) return;
        g.TranslateTransform((ClientSize.Width - 800 * scale) / 2,
            (ClientSize.Height - 600 * scale) / 2);
        g.ScaleTransform(scale, scale);
        using var field = new SolidBrush(Color.FromArgb(19, 28, 44));
        g.FillRectangle(field, 0, 0, 800, 600);
        using var grid = new Pen(Color.FromArgb(29, 42, 63));
        for (int x = 0; x <= 800; x += 50) g.DrawLine(grid, x, 0, x, 600);
        for (int y = 0; y <= 600; y += 50) g.DrawLine(grid, 0, y, 800, y);
        using var center = new Pen(Color.FromArgb(70, 88, 115)) { DashStyle = DashStyle.Dash };
        g.DrawLine(center, 0, 300, 800, 300);
        g.SetClip(new RectangleF(0, 0, 800, 600));
        if (State == null)
        {
            using var font = new Font("Segoe UI", 16);
            g.DrawString("Ожидание состояния игры...", font, Brushes.White, 245, 285);
            return;
        }
        foreach (var barrier in State.Barriers)
        {
            if (barrier.Hp <= 0) continue;
            using var brush = new SolidBrush(barrier.Hp switch
            {
                3 => Color.FromArgb(75, 190, 160),
                2 => Color.FromArgb(236, 190, 95),
                _ => Color.FromArgb(218, 112, 90)
            });
            g.FillRectangle(brush, barrier.X - 25, barrier.Y - 7.5f, 50, 15);
        }
        foreach (Projectile p in State.Projectiles)
        {
            using var brush = new SolidBrush((You < 0 ? p.Owner == 0 : p.Owner == You) ? Own : Enemy);
            g.FillRectangle(brush, p.X - 3, p.Y - 6, 6, 12);
        }
        for (int i = 0; i < State.Players.Length; i++)
        {
            Player p = State.Players[i];
            using var brush = new SolidBrush((You < 0 ? i == 0 : i == You) ? Own : Enemy);
            g.FillRectangle(brush, p.X - 20, p.Y - 10, 40, 20);
            g.FillRectangle(Brushes.AliceBlue, p.X - 5, p.Y - 4, 10, 8);
        }
        g.ResetClip();
    }
}
