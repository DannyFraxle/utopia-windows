using System.Drawing.Imaging;
using Utopia.Scaling;

namespace Utopia.Ui;

/// <summary>What the game's screen is showing, as far as laying it over the full map is concerned.</summary>
internal enum GameScreen
{
    Main,       // the map and its panels: the panels go over the full map
    Popup,      // a window over the game's map: shown over the dimmed full map
    Full,       // anything else (intro, radar, council, disk): shown as it is
}

/// <summary>
/// The game's panels cut out of its 320 x 200 screen and placed round the edges of the window, and the
/// way back from a point of the window to a point of that screen.
/// </summary>
internal sealed class Hud
{
    private const uint Clear = 0xFFFF00FF;     // marks what is to be see-through while it is being enlarged
    private readonly uint[] looked = new uint[Width * Height];
    private readonly Dictionary<Rectangle, (int Hash, Bitmap Picture)> cutOuts = [];
    private ScaleFx scaler;

    private const int Width = 320, Height = 200, RightColumn = 240, LowerIcons = 98;

    // Places on the game's screen.
    private static readonly Rectangle Date = new(3, 0, 58, 11), Money = new(108, 0, 60, 11), Quality = new(218, 0, 52, 11),
        Radar = new(256, 21, 64, 35), Icons = new(268, 59, 48, 100), Message = new(0, 159, 256, 9), Info = new(0, 168, 320, 32),
        Arrows = new(216, 122, 46, 30);          // the four buttons that scroll the view, over the game's map

    private Rectangle popup;
    private bool topRightCovered;              // some popups put a second box over the radar and top icons

    private readonly List<(Rectangle Source, RectangleF Place)> pieces = [];

    private bool messageShown;
    private RectangleF switches;               // the map's own buttons, under the icons
    private (int Hash, Bitmap Picture) switchPicture, zoomPicture;
    private RectangleF zooms;                  // the zoom buttons, under the switches

    /// <summary>The zoom button under a point of the window: 0 minus, 1 plus, or -1.</summary>
    public int ZoomAt(Point p)
    {
        if (zooms.IsEmpty) return -1;
        var at = new PointF((p.X - zooms.X) / Scale, (p.Y - zooms.Y) / Scale);
        for (int i = 0; i < 2; i++)
            if (((RectangleF)SwitchPanel.Button(i)).Contains(at)) return i;
        return -1;
    }

    /// <summary>The switch under a point of the window (see SwitchPanel), or -1.</summary>
    public int SwitchAt(Point p)
    {
        if (switches.IsEmpty) return -1;
        var at = new PointF((p.X - switches.X) / Scale, (p.Y - switches.Y) / Scale);
        for (int i = 0; i < SwitchPanel.Count; i++)
            if (((RectangleF)SwitchPanel.Button(i)).Contains(at)) return i;
        return -1;
    }

    /// <summary>Draws the switches from a screen smoothed n times, those in on (one bit each) lit.</summary>
    public void DrawSwitches(Graphics g, int n, int on, int spent)
    {
        if (switches.IsEmpty) return;
        var icons = new uint[Icons.Width * Icons.Height];
        for (int y = 0; y < Icons.Height; y++)
            Array.Copy(looked, (Icons.Y + y) * Width + Icons.X, icons, y * Icons.Width, Icons.Width);
        Panel(g, icons, n, on, SwitchPanel.Compose, SwitchPanel.Height, switches, ref switchPicture);
        Panel(g, icons, n, spent, SwitchPanel.ComposeZooms, SwitchPanel.ZoomHeight, zooms, ref zoomPicture);
    }

    /// <summary>Draws one panel of buttons, composing and smoothing it again only when it has changed.</summary>
    private void Panel(Graphics g, uint[] icons, int n, int state, Func<uint[], int, uint[]> compose, int height,
        RectangleF place, ref (int Hash, Bitmap Picture) kept)
    {
        var code = new HashCode();
        foreach (uint c in icons) code.Add(c);
        code.Add(state);
        code.Add(n);
        int hash = code.ToHashCode();
        if (kept.Picture == null || kept.Hash != hash)
        {
            var art = compose(icons, state);
            var large = art;
            if (n == ScaleFx.Factor)
            {
                large = new uint[art.Length * n * n];
                (scaler ??= new ScaleFx()).Scale(art, SwitchPanel.Width, height, large);
            }
            kept.Picture?.Dispose();
            kept = (hash, new Bitmap(SwitchPanel.Width * n, height * n, PixelFormat.Format32bppPArgb));
            Screen_.Fill(kept.Picture, large);
        }
        g.DrawImage(kept.Picture, place);
    }

    public GameScreen State { get; private set; } = GameScreen.Full;

    /// <summary>Window pixels for each pixel of the game's screen.</summary>
    public float Scale { get; private set; } = 3;

    /// <summary>Looks at the screen to see what it is showing.</summary>
    public void Look(uint[] screen, Machine machine)
    {
        bool graphics = machine.Vga.Mode > 3;
        if (graphics) Array.Copy(screen, looked, looked.Length);
        // The line for messages is only worth showing when there is yellow text on it.
        messageShown = false;
        for (int i = Message.Top * Width; graphics && !messageShown && i < Message.Bottom * Width; i++)
            messageShown = (screen[i] >> 16 & 255) > 180 && (screen[i] >> 8 & 255) > 180 && (screen[i] & 255) < 90;

        if (!graphics || !HasPanel(screen)) State = GameScreen.Full;
        else if (Dark(screen, 275, 65, 13, 12) >= 12)            // the first icon has its picture
        {
            State = GameScreen.Main;
            // Boxes drawn a while ago have gone again. (One just drawn may be a popup still on its way.)
            machine.Windows.RemoveAll(w => w.At < machine.Count - machine.Rate / 2);
        }
        else
        {
            // A popup greys the icons out. The game's own box drawing says where it is. Boxes over the
            // panels at the right are left to the panels.
            popup = Rectangle.Empty;
            topRightCovered = machine.Windows.Any(w => w.Box.Left >= RightColumn && w.Box.Top < Radar.Bottom);
            foreach (var (box, _) in machine.Windows)
                if (box.Left < RightColumn && box.Top < Info.Top)
                    popup = popup.IsEmpty ? box : Rectangle.Union(popup, box);
            popup.Intersect(new Rectangle(0, 0, Width, Height));
            State = popup.IsEmpty ? GameScreen.Main : GameScreen.Popup;
        }
    }

    private static bool IsDark(uint c) => (c >> 16 & 255) < 50 && (c >> 8 & 255) < 50 && (c & 255) < 50;

    private static int Dark(uint[] screen, int left, int top, int width, int height)
    {
        int count = 0;
        for (int y = top; y < top + height; y++)
            for (int x = left; x < left + width; x++)
                if (IsDark(screen[y * Width + x])) count++;
        return count;
    }

    /// <summary>The dark lines beside and between the two columns of icons.</summary>
    private static bool HasPanel(uint[] screen)
    {
        int dark = 0;
        for (int y = 90; y <= 150; y += 5)
            foreach (int x in (ReadOnlySpan<int>)[268, 291, 315])
                if (IsDark(screen[y * Width + x])) dark++;
        return dark >= 35;                                       // of 39
    }

    /// <summary>Places the panels for a window of this size.</summary>
    public void Arrange(Size window)
    {
        Scale = Math.Max(1.5f, Math.Min(window.Width / 400f, window.Height / 270f));
        float k = Scale, gap = 3 * k;
        pieces.Clear();
        void Put(Rectangle source, float x, float y) => pieces.Add((source, new RectangleF(x, y, source.Width * k, source.Height * k)));

        float infoTop = window.Height - Info.Height * k;
        // A popup that reaches the bottom of the screen takes the panel there with it.
        bool covered = State == GameScreen.Popup && popup.Bottom > Info.Top + 2;
        if (covered) infoTop = window.Height;
        if (State == GameScreen.Popup)
        {
            float fit = Math.Min(k, Math.Min(window.Width * 0.9f / popup.Width, infoTop * 0.95f / popup.Height));
            pieces.Add((popup, new RectangleF((window.Width - popup.Width * fit) / 2, Math.Max(0, (infoTop - popup.Height * fit) / 2),
                popup.Width * fit, popup.Height * fit)));
        }
        else
        {
            Put(Date, gap, gap);
            Put(Money, (window.Width - Money.Width * k) / 2, gap);
            Put(Quality, window.Width - (Radar.Width + Quality.Width) * k - 2 * gap, gap);
        }
        switches = State == GameScreen.Main
            ? new RectangleF(window.Width - SwitchPanel.Width * k - gap, (Radar.Height + Icons.Height) * k + 3 * gap, SwitchPanel.Width * k, SwitchPanel.Height * k)
            : RectangleF.Empty;
        zooms = switches.IsEmpty ? RectangleF.Empty
            : new RectangleF(switches.X, switches.Bottom + gap, SwitchPanel.Width * k, SwitchPanel.ZoomHeight * k);
        // Where a popup's second box covers them, leave them out, down to the icons still in use.
        int cut = State == GameScreen.Popup && topRightCovered ? LowerIcons - Icons.Top : 0;
        if (cut == 0) Put(Radar, window.Width - Radar.Width * k - gap, gap);
        Put(Rectangle.FromLTRB(Icons.Left, Icons.Top + cut, Icons.Right, Icons.Bottom),
            window.Width - Icons.Width * k - gap, (Radar.Height + cut) * k + 2 * gap);
        if (messageShown && State == GameScreen.Main) Put(Message, (window.Width - Message.Width * k) / 2, infoTop - Message.Height * k);
        if (!covered) Put(Info, (window.Width - Info.Width * k) / 2, infoTop);
        if (State == GameScreen.Main)
        {
            // In the bottom corner, or above the bottom panel if the window is too narrow for both.
            float x = window.Width - Arrows.Width * k - gap;
            float bottom = x < (window.Width + Info.Width * k) / 2 ? infoTop : window.Height;
            Put(Arrows, x, bottom - Arrows.Height * k - gap);
        }
    }

    /// <summary>The point of the game's screen under a point of the window, if a panel is there.</summary>
    public bool ToGame(Point p, out PointF game)
    {
        // Last first: later panels are drawn over earlier ones.
        for (int i = pieces.Count - 1; i >= 0; i--)
        {
            var (source, place) = pieces[i];
            if (!place.Contains(p)) continue;
            game = Map(source, place, p);
            return true;
        }
        game = default;
        // With a popup open the whole window belongs to it: take the nearest point of the popup.
        if (State != GameScreen.Popup || pieces.Count == 0) return false;
        var (rectangle, where) = pieces[0];
        game = Map(rectangle, where, new PointF(Math.Clamp(p.X, where.Left, where.Right - 1), Math.Clamp(p.Y, where.Top, where.Bottom - 1)));
        return false;
    }

    private static PointF Map(Rectangle source, RectangleF place, PointF p) =>
        new(source.X + (p.X - place.X) * source.Width / place.Width, source.Y + (p.Y - place.Y) * source.Height / place.Height);

    /// <summary>The popup's place on the game's screen, and where it is in the window.</summary>
    public (Rectangle Source, RectangleF Place)? Popup => State == GameScreen.Popup && pieces.Count > 0 ? pieces[0] : null;

    /// <summary>Beside the popup, level with a row of the game's screen.</summary>
    public (PointF At, float Pixel)? BesidePopup(float row)
    {
        if (State != GameScreen.Popup || pieces.Count == 0) return null;
        var (source, place) = pieces[0];
        float k = place.Width / source.Width;
        return (new PointF(place.Right + 3 * k, place.Y + (row + 3 - source.Y) * k), k);
    }

    /// <summary>Which way the scroll button under a point of the game's screen goes: each is -1 or 1. Else empty.</summary>
    public static Point ArrowAt(PointF game)
    {
        if (!((RectangleF)Arrows).Contains(game)) return Point.Empty;
        // The two arrowheads in the middle do nothing.
        if (game.X >= 230 && game.X < 248 && game.Y >= 131 && game.Y < 138) return Point.Empty;
        return new Point(game.X < Arrows.Left + Arrows.Width / 2 ? -1 : 1, game.Y < 137 ? -1 : 1);
    }

    /// <summary>Draws the panels from a picture of the game's screen at any whole size.</summary>
    public void Draw(Graphics g, Bitmap screen)
    {
        int n = screen.Width / Width;
        foreach (var (source, place) in pieces)
        {
            // The readouts and the corner view lose their grey backing, so the map shows round them.
            if (source == Date || source == Money || source == Quality || source == Radar || source == Arrows)
                g.DrawImage(CutOut(source, n), place);
            else
                g.DrawImage(screen, place, new RectangleF(source.X * n, source.Y * n, source.Width * n, source.Height * n), GraphicsUnit.Pixel);
        }
    }

    /// <summary>A piece of the screen without its backing, enlarged n times (1 or ScaleFX's 3).</summary>
    private Bitmap CutOut(Rectangle source, int n)
    {
        int w = source.Width, h = source.Height;
        var art = new uint[w * h];
        for (int y = 0; y < h; y++)
            Array.Copy(looked, (source.Y + y) * Width + source.X, art, y * w, w);
        var code = new HashCode();
        foreach (uint c in art) code.Add(c);
        code.Add(n);
        int hash = code.ToHashCode();
        if (cutOuts.TryGetValue(source, out var kept) && kept.Hash == hash) return kept.Picture;

        var cut = source == Radar ? CutView(art, w, h) : source == Arrows ? CutArrows(art, w, h) : CutLettering(art, w, h);
        var large = cut;
        if (n == ScaleFx.Factor)
        {
            large = new uint[cut.Length * n * n];
            (scaler ??= new ScaleFx()).Scale(cut, w, h, large);
        }
        for (int i = 0; i < large.Length; i++) large[i] = large[i] == Clear ? 0 : large[i] | 0xFF000000;

        kept.Picture?.Dispose();
        var picture = new Bitmap(w * n, h * n, PixelFormat.Format32bppPArgb);
        Screen_.Fill(picture, large);
        cutOuts[source] = (hash, picture);
        return picture;
    }

    /// <summary>
    /// The scroll buttons without the map behind them: what their yellow outlines enclose, the shading of
    /// the arrowheads, and the raised edge underneath.
    /// </summary>
    private static uint[] CutArrows(uint[] art, int w, int h)
    {
        static int R(uint c) => (int)(c >> 16 & 255);
        static int G(uint c) => (int)(c >> 8 & 255);
        static int B(uint c) => (int)(c & 255);
        bool Yellow(int i) => R(art[i]) > 180 && G(art[i]) > 180 && B(art[i]) < 90;

        // Outside is whatever can be reached from the edge without crossing yellow.
        var outside = new bool[art.Length];
        var next = new Stack<(int X, int Y)>();
        void Visit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= w || y >= h || outside[y * w + x] || Yellow(y * w + x)) return;
            outside[y * w + x] = true;
            next.Push((x, y));
        }
        for (int x = 0; x < w; x++) { Visit(x, 0); Visit(x, h - 1); }
        for (int y = 0; y < h; y++) { Visit(0, y); Visit(w - 1, y); }
        while (next.TryPop(out var at))
        {
            Visit(at.X - 1, at.Y);
            Visit(at.X + 1, at.Y);
            Visit(at.X, at.Y - 1);
            Visit(at.X, at.Y + 1);
        }

        var cut = (uint[])art.Clone();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                bool shading = R(art[i]) is > 160 and < 190 && G(art[i]) is > 75 and < 110 && B(art[i]) < 30;
                bool underside = y >= 25 && (x is >= 1 and <= 20 || x is >= 25 and <= 44);
                if (outside[i] && !shading && !underside) cut[i] = Clear;
            }
        return cut;
    }

    /// <summary>The yellow letters only, with a dark edge so that they can be read over any ground.</summary>
    private static uint[] CutLettering(uint[] art, int w, int h)
    {
        bool Letter(int x, int y) => x >= 0 && y >= 0 && x < w && y < h
            && (art[y * w + x] >> 16 & 255) > 180 && (art[y * w + x] >> 8 & 255) > 180 && (art[y * w + x] & 255) < 90;

        var cut = new uint[art.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool edge = false;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++) edge |= Letter(x + dx, y + dy);
                cut[y * w + x] = Letter(x, y) ? art[y * w + x] : edge ? 0xFF000000 : Clear;
            }
        return cut;
    }

    /// <summary>The tiles of the corner view; outside them only the grey goes, not anything standing over the edge.</summary>
    private static uint[] CutView(uint[] art, int w, int h)
    {
        var cut = (uint[])art.Clone();
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // A diamond 64 by 32, with the few rows of its lower edge below.
                float across = MathF.Abs(x + 0.5f - w / 2f) / (w / 2f);
                bool inside = y + 0.5f >= 16.5f - 16.5f * (1 - across) && y + 0.5f <= 19 + 16 * (1 - across);
                uint c = art[y * w + x];
                int r = (int)(c >> 16 & 255), g = (int)(c >> 8 & 255), b = (int)(c & 255);
                bool grey = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < 24 && r < 130;
                if (!inside && grey) cut[y * w + x] = Clear;
            }
        return cut;
    }
}
