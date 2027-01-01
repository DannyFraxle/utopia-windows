namespace Utopia.Ui;

/// <summary>
/// The buttons beside a number the game is asking for: less, more and done. Held down, less and more
/// repeat and then go faster.
/// </summary>
internal sealed class Stepper(NumberEntry entry)
{
    private const double FirstRepeat = 0.4, Repeat = 0.07;

    private Rectangle less, more, done;
    private int held;                          // -1, 1 or not
    private double since, next;

    /// <summary>The buttons are wanted; Arrange says where.</summary>
    public bool Shown { get; private set; }

    /// <summary>Puts the buttons in a row from a point, each this size.</summary>
    public void Arrange(PointF at, float size, Size window)
    {
        Shown = entry.Active;
        if (!Shown) { held = 0; return; }
        int s = (int)Math.Max(24, size);
        int x = (int)Math.Clamp(at.X, 0, Math.Max(0, window.Width - 3 * s - 8)), y = (int)Math.Clamp(at.Y - s / 2, 0, Math.Max(0, window.Height - s));
        less = new Rectangle(x, y, s, s);
        more = new Rectangle(x + s + 4, y, s, s);
        done = new Rectangle(x + 2 * s + 8, y, s, s);
    }

    /// <summary>A press of the mouse: true if it was on a button.</summary>
    public bool Press(Point p, double now, Action enter)
    {
        if (!Shown) return false;
        if (done.Contains(p))
        {
            enter();
            return true;
        }
        held = less.Contains(p) ? -1 : more.Contains(p) ? 1 : 0;
        if (held == 0) return false;
        since = now;
        next = now + FirstRepeat;
        Step(now);
        return true;
    }

    /// <summary>Lets go: true if a button was held.</summary>
    public bool Release()
    {
        bool was = held != 0;
        held = 0;
        return was;
    }

    /// <summary>Repeats a held button.</summary>
    public void Tick(double now)
    {
        if (held == 0 || now < next) return;
        next = now + Repeat;
        Step(now);
    }

    private void Step(double now)
    {
        double time = now - since;
        int step = entry.IsMoney ? time < 1.5 ? 100 : time < 3 ? 1000 : 10000
            : entry.Room <= 3 ? 1 : time < 1.5 ? 1 : time < 3 ? 10 : 100;
        int value = entry.Value;
        // Held, it moves to round numbers of the step.
        int to = time < FirstRepeat ? value + held * step : held > 0 ? (value / step + 1) * step : (value - 1) / step * step;
        entry.Set(to);
    }

    public void Draw(Graphics g)
    {
        if (!Shown) return;
        using var face = new SolidBrush(Color.FromArgb(235, 96, 96, 140));
        using var pressed = new SolidBrush(Color.FromArgb(255, 60, 60, 96));
        using var edge = new Pen(Color.Black, 2);
        using var mark = new Pen(Color.FromArgb(255, 232, 232, 0), Math.Max(3, less.Width / 9f));
        foreach (var (box, which) in new[] { (less, -1), (more, 1), (done, 0) })
        {
            g.FillRectangle(which != 0 && which == held ? pressed : face, box);
            g.DrawRectangle(edge, box);
            float m = box.X + box.Width / 2f, n = box.Y + box.Height / 2f, r = box.Width * 0.28f;
            if (which != 0) g.DrawLine(mark, m - r, n, m + r, n);
            if (which > 0) g.DrawLine(mark, m, n - r, m, n + r);
            if (which == 0) g.DrawLines(mark, [new PointF(m - r, n), new PointF(m - r / 4, n + r * 0.7f), new PointF(m + r, n - r * 0.7f)]);
        }
    }
}
