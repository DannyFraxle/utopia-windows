using System.Diagnostics;
using System.Drawing.Drawing2D;

namespace Utopia;

/// <summary>
/// The game window. The mouse wheel zooms around the pointer, Ctrl + middle button resets the zoom, F11 is full screen.
/// F5 adds reverb to the Amiga tunes.
/// F6 makes the tunes follow on, Music 2, 3, 4, instead of repeating the one picked.
/// F7 switches the map effects off and on, F8 the ScaleFX smoothing.
/// The full map is the main view, with the game's panels laid over it; F9 swaps to the original screen. On the map:
///   left drag       box select your tanks and craft (left click picks one; Shift adds)
///   left click      on the ground, the same as clicking that spot in the game (place a building, marker, and so on)
///   right click     with units selected, attack the alien there or move (Shift: craft hover instead of landing);
///                   with nothing selected, a right click in the game
///   S               stop (craft land)
///   Ctrl + 1-9      remember the selection as a group; 1-9 brings it back
///   screen edge     with the pointer there, the map scrolls
///   wheel           zoom, out to the whole map; right or middle drag, or arrow keys, move the map
///   Ctrl + middle   show the whole map
/// </summary>
internal sealed class GameWindow : Form
{
    private readonly Machine machine;
    private readonly uint[] frame = new uint[320 * 200];
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 10 };
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double last;
    private Bitmap screen;              // the game's screen at its own size
    private readonly Scaling.ScaledPicture smooth = new(320, 200);
    private bool smoothing = true;
    private double smoothedAt;
    private float zoom = 1;
    private PointF pan;                  // top-left of the visible part, as a fraction of the screen
    private int buttons;
    private FormBorderStyle borderBefore;

    private readonly Sound.SoundService sound;
    private readonly Map.MapView map;
    private readonly Effects.Teleports teleports;
    private readonly Effects.GameScreenEffects screenEffects;
    private bool classic;                // F9: the original screen instead of the full map
    private Point scrolling;             // which way a held scroll button points
    private Ui.Stepper stepper;          // - and + beside a number the game is asking for
    private bool moneyCheat;             // F4: keeps the money full
    private Point mouseAt;
    private bool onSwitch;               // the button went down on one of them
    private int valueScreen;             // which screen of clickable values was last drawn
    private double scrollingSince;
    private bool mapOpened, overlaid;
    private readonly Ui.Hud hud = new();
    private readonly Ui.GamePointer pointer;
    private Map.GameMap palette;
    private readonly Queue<(double Wait, Action Do)> clicks = new(); // a click on the map being passed to the game
    private double clickDue, pressedInGame;
    private readonly Queue<(PointF At, int Button)> waiting = new(); // clicks made while one is being passed on
    private readonly Queue<(double At, Action Do)> later = new();    // keys to press shortly
    private bool onPanel;                // the button went down on a panel, so the game has the mouse
    private Point dragFrom, pressedAt;
    private bool clicking;               // a button went down and has not moved far: not a drag
    private bool selecting;              // the left button is down on the map
    private double mapChecked, ordersChecked, effectsDrawn;
    private int stepsDrawn;
    private double mapInterval = 0.066;
    private bool fast = true;                          // F3

    public GameWindow(Machine machine, Sound.SoundService sound)
    {
        this.machine = machine;
        this.sound = sound;
        teleports = new Effects.Teleports(machine);
        screenEffects = new Effects.GameScreenEffects(machine);
        machine.OwnPointer = true;
        pointer = new Ui.GamePointer(machine);
        palette = new Map.GameMap(machine);
        map = new Map.MapView(machine, teleports);
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath);     // the program's own, from Utopia.ico
        SetTitle();
        ResizeRedraw = true;
        ClientSize = new Size(1280, 800);
        BackColor = Color.Black;
        DoubleBuffered = true;
        KeyPreview = true;
        timer.Tick += (_, _) => Advance();
        timer.Start();
    }

    private void Advance()
    {
        double now = clock.Elapsed.TotalSeconds, elapsed = Math.Min(now - last, 0.1);
        last = now;
        machine.Speed = !map.Available ? 1 : fast ? Machine.FastSpeed : Machine.OriginalSpeed;        // not the intro, which keeps time with its music
        machine.Run((long)(elapsed * machine.Rate));
        if (machine.Exited) { Close(); return; }
        if (now - ordersChecked >= 0.25)       // attack orders carry on with the map closed
        {
            ordersChecked = now;
            map.Units.Update();
        }
        screen?.Dispose();
        screen = Screen_.Capture(machine, frame);
        bool graphics = machine.Vga.Mode > 3;
        var before = hud.State;
        hud.Look(frame, machine);
        // Not until a map is up: before that there is no money to fill.
        if (moneyCheat && map.Available) machine.Numbers.FillMoney();

        bool overlay = !classic && map.Available && hud.State != Ui.GameScreen.Full;
        if (overlay && !mapOpened)
        {
            map.Open(ClientSize);
            mapOpened = true;
        }
        if (!map.Available) mapOpened = false;
        bool redraw = overlay != overlaid || hud.State != before;
        overlaid = overlay;
        if (overlay)
        {
            hud.Arrange(ClientSize);
            map.Outline = false;
            map.MessageTop = (int)(16 * hud.Scale);
            // One step a tick, each a while after the last was really done, however late that was.
            if (clicks.Count > 0 && now >= clickDue)
            {
                clicks.Dequeue().Do();
                if (clicks.Count > 0) clickDue = now + clicks.Peek().Wait;
            }
            if (hud.State != Ui.GameScreen.Main) waiting.Clear();   // a window has come up: they were for the map
            else if (clicks.Count == 0 && waiting.Count > 0) NextClick(now);
            redraw |= ScrollAtEdges(elapsed);
            if (hud.State != Ui.GameScreen.Main) scrolling = Point.Empty;
            if (!scrolling.IsEmpty && now - scrollingSince >= 0.35)
            {
                map.Scroll(scrolling, (float)(EdgeSpeed * elapsed) / 3);
                redraw = true;
            }
            // Smoothing still to do is picked up on a later tick: asking for it from the paint itself
            // crowds out the timer and the mouse, and the game all but stops.
            redraw |= map.Unfinished;
            // Drawn on every animation step (about 17 a second): looking on a clock of our own would
            // miss some and show others twice.
            if (machine.AnimationSteps != stepsDrawn || now - mapChecked >= mapInterval)
            {
                mapChecked = now;
                stepsDrawn = machine.AnimationSteps;
                if (hud.State == Ui.GameScreen.Main) map.FindColony();
                redraw |= map.Refresh();
                // As often as the machine can manage, for smooth movement, without crowding out the rest.
                mapInterval = Math.Clamp(map.Cost * 1.8, 0.03, 0.066);
            }
        }
        else { clicks.Clear(); waiting.Clear(); }

        UpdatePointer();

        if (later.Count > 0 && now >= later.Peek().At) later.Dequeue().Do();
        stepper ??= new Ui.Stepper(machine.Numbers);
        bool stepping = stepper.Shown;
        ArrangeStepper();
        stepper.Tick(now);
        if (stepper.Shown != stepping) Invalidate();
        if (machine.Numbers.Screen != valueScreen) { valueScreen = machine.Numbers.Screen; Invalidate(); }

        // Smoothing takes some work, so at most 30 new pictures of the game's screen a second, and only new ones.
        if (graphics && now - smoothedAt >= 1.0 / 30)
        {
            smoothedAt = now;
            if (smoothing) redraw |= smooth.Update(frame);
        }
        if (!smoothing || !graphics) redraw |= !overlay;

        // Effects move, so they want a new picture about thirty times a second.
        bool moving = overlay ? map.Effects || map.ShowPower : Teleporting;
        if (redraw || moving && now - effectsDrawn >= 0.033)
        {
            effectsDrawn = now;
            Invalidate();
        }
    }

    /// <summary>
    /// Lights up the places where a click changes a value, brighter under the mouse. window is the game's
    /// box; shown is the part of its screen that is at place in this window.
    /// </summary>
    private void PaintClickable(Graphics g, Rectangle window, Rectangle shown, RectangleF place)
    {
        if (machine.Numbers.Screen == 0) return;
        float k = place.Width / shown.Width;
        using var fill = new SolidBrush(Color.FromArgb(30, 255, 255, 120));
        using var over = new SolidBrush(Color.FromArgb(75, 255, 255, 120));
        using var edge = new Pen(Color.FromArgb(90, 255, 255, 120), 1);
        using var bright = new Pen(Color.FromArgb(230, 255, 255, 0), 2);
        foreach (var area in machine.Numbers.Clickable(window))
        {
            var r = new RectangleF(place.X + (area.X - shown.X) * k, place.Y + (area.Y - shown.Y) * k, area.Width * k, area.Height * k);
            r.Inflate(-1, -1.5f);
            bool hot = r.Contains(mouseAt);
            g.FillRectangle(hot ? over : fill, r);
            g.DrawRectangle(hot ? bright : edge, r.X, r.Y, r.Width, r.Height);
        }
    }

    /// <summary>The buttons go beside the window asking for the number, or else just after the digits.</summary>
    private void ArrangeStepper()
    {
        var place = machine.Numbers.Place;
        if (overlaid && hud.BesidePopup(place.Y) is var (beside, pixel)) stepper.Arrange(beside, 11 * pixel, ClientSize);
        else
        {
            var picture = Picture();
            float k = picture.Width / 320;
            var after = new PointF(picture.X + (place.X + machine.Numbers.Room * 7 + 24) * k, picture.Y + (place.Y + 3) * k);
            stepper.Arrange(after, 11 * k, ClientSize);
        }
    }

    /// <summary>Presses Enter in the game, putting the present value in the box first if nothing has been typed.</summary>
    private void EnterNumber()
    {
        machine.Numbers.Set(machine.Numbers.Value);
        var at = clock.Elapsed.TotalSeconds;
        later.Enqueue((at + 0.1, () => Send(Keys.Enter, true)));
        later.Enqueue((at + 0.15, () => Send(Keys.Enter, false)));
    }

    /// <summary>Keeps the Windows cursor looking like the game's pointer, at the size of what it is over.</summary>
    private void UpdatePointer()
    {
        if (!map.Available && machine.PointerVersion == 0) { Cursor = Cursors.Default; return; }
        float scale = overlaid ? hud.Scale : Picture().Width / 320 * zoom;
        if (!palette.IsLoaded) palette = new Map.GameMap(machine);
        if (pointer.Update(scale, palette.Colours, out var cursor)) Cursor = cursor;
    }

    private static readonly Version version = typeof(GameWindow).Assembly.GetName().Version;
    private static string Release => $"{version.Major}.{version.Minor} build {version.Build}";

    private void SetTitle() =>
        Text = $"Utopia {Release} - {sound.Description} (F10 changes)   F3 speed {(fast ? "fast" : "original")}   F5 reverb {(sound.Reverb ? "on" : "off")}   F6 tunes {(sound.Sequence ? "in sequence" : "single")}   F4 money cheat {(moneyCheat ? "on" : "off")}   F9 original screen   F7 effects   F8 smoothing {(smoothing ? "on" : "off")}";

    /// <summary>Smoothing applies to the graphics screen, not to the text screens.</summary>
    private bool Smoothed => smoothing && machine.Vga.Mode > 3;

    private const int EdgeWidth = 6;             // how near the edge the pointer scrolls the full map
    private const float EdgeSpeed = 900;         // window pixels a second

    /// <summary>Stands in for the mouse's position in test scripts, which must not move the real one.</summary>
    internal Point? TestPointer;

    private bool ScrollAtEdges(double elapsed)
    {
        // Not with a button down (that would move the map under a selection box), nor behind other windows.
        if (hud.State != Ui.GameScreen.Main || MouseButtons != MouseButtons.None || TestPointer == null && ActiveForm != this) return false;
        var p = TestPointer ?? PointToClient(System.Windows.Forms.Cursor.Position);
        if (!ClientRectangle.Contains(p)) return false;
        int x = p.X < EdgeWidth ? 1 : p.X >= ClientSize.Width - EdgeWidth ? -1 : 0;
        int y = p.Y < EdgeWidth ? 1 : p.Y >= ClientSize.Height - EdgeWidth ? -1 : 0;
        if (x == 0 && y == 0) return false;
        int step = Math.Max(1, (int)Math.Round(EdgeSpeed * elapsed));
        map.Pointer = p;                         // the square goes along with it
        map.Drag(x * step, y * step);
        return true;
    }

    private bool Teleporting => map.Effects && machine.Vga.Mode > 3 && teleports.Active;

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        map?.Resize(ClientSize);
    }

    /// <summary>Where the picture goes: 320 x 200 with square pixels, centred.</summary>
    private RectangleF Picture()
    {
        float w = Math.Min(ClientSize.Width, ClientSize.Height * 1.6f), h = w / 1.6f;
        return new RectangleF((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        if (overlaid)
        {
            map.Paint(g);
            if (screen == null) return;
            if (hud.State == Ui.GameScreen.Popup)
            {
                using var shade = new SolidBrush(Color.FromArgb(120, Color.Black));
                g.FillRectangle(shade, ClientRectangle);
            }
            g.InterpolationMode = Smoothed ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            hud.Draw(g, Smoothed ? smooth.Bitmap : screen);
            hud.DrawSwitches(g, Smoothed ? smooth.Bitmap.Width / 320 : 1,
                (map.ShowOre ? 1 : 0) | (map.ShowFuel ? 2 : 0) | (map.ShowRange ? 4 : 0) | (map.ShowPower ? 8 : 0),
                (map.Magnification <= Ui.SwitchPanel.Zooms[0] * 1.01f ? 1 : 0) | (map.Magnification >= Ui.SwitchPanel.Zooms[^1] * 0.99f ? 2 : 0));
            if (hud.Popup is var (part, place)) PaintClickable(g, part, part, place);
            stepper?.Draw(g);
            return;
        }
        if (screen == null) return;
        var picture = Smoothed ? smooth.Bitmap : screen;
        if (Teleporting) picture = screenEffects.Render(picture, teleports);
        g.InterpolationMode = Smoothed ? InterpolationMode.Bilinear : InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        var source = new RectangleF(pan.X * picture.Width, pan.Y * picture.Height, picture.Width / zoom, picture.Height / zoom);
        g.DrawImage(picture, Picture(), source, GraphicsUnit.Pixel);
        // The original screen: the game's last box on the left says how wide the window of values is.
        var box = machine.Windows.LastOrDefault(w => w.Box.Left < 240 && w.Box.Top < 160).Box;
        if (!box.IsEmpty && zoom == 1) PaintClickable(g, box, new Rectangle(0, 0, 320, 200), Picture());
        stepper?.Draw(g);
    }

    private PointF Fraction(Point p)
    {
        var r = Picture();
        return new PointF(Math.Clamp((p.X - r.X) / r.Width, 0, 1), Math.Clamp((p.Y - r.Y) / r.Height, 0, 1));
    }

    // The intro only listens to the keyboard, so there a click is a press of the space bar.
    private bool InIntro => machine.Dos.Next.Count > 0;     // the game itself is still waiting its turn

    private void SendMouse(Point p)
    {
        var f = Fraction(p);
        machine.Mouse((int)((pan.X + f.X / zoom) * 639), (int)((pan.Y + f.Y / zoom) * 199), buttons);
    }

    private static bool Moved(Point a, Point b) => Math.Abs(a.X - b.X) + Math.Abs(a.Y - b.Y) > Slip;

    private void SendToGame(PointF game) => machine.Mouse((int)(game.X * 2), (int)game.Y, buttons);

    /// <summary>Does a click at a spot of the full map in the game. Quick clicks take their turn.</summary>
    private void ClickInGame(Point p, int button)
    {
        if (waiting.Count < 8 && map.CellPoint(p, out var at)) waiting.Enqueue((at, button));
    }

    /// <summary>Starts on the next click: brings its spot into the game's view, then moves, presses and lets go.</summary>
    private void NextClick(double now)
    {
        var (at, button) = waiting.Dequeue();
        map.Bring(at);
        clickDue = now + 0.12;
        clicks.Enqueue((0.12, () => SendToGame(map.OnGameScreen(at))));
        clicks.Enqueue((0.08, () => { buttons |= button; SendToGame(map.OnGameScreen(at)); }));
        clicks.Enqueue((0.12, () => { buttons &= ~button; SendToGame(map.OnGameScreen(at)); }));
    }

    // How far the mouse may slip during a click before it counts as a drag.
    private const int Slip = 14;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        mouseAt = e.Location;
        if (valueScreen != 0) Invalidate();
        if (!overlaid) { SendMouse(e.Location); return; }
        bool panel = hud.ToGame(e.Location, out var game);
        PointAt(panel || onPanel || hud.State != Ui.GameScreen.Main ? null : e.Location);
        if (onPanel || (panel || hud.State == Ui.GameScreen.Popup) && e.Button == MouseButtons.None)
        {
            if (clicks.Count == 0) SendToGame(game);
            return;
        }
        if (clicking && Moved(e.Location, pressedAt)) clicking = false;
        if (!clicking && e.Button == MouseButtons.Left && selecting)
        {
            map.Box = Rectangle.FromLTRB(Math.Min(e.X, pressedAt.X), Math.Min(e.Y, pressedAt.Y),
                Math.Max(e.X, pressedAt.X), Math.Max(e.Y, pressedAt.Y));
            Invalidate();
        }
        else if (!clicking && e.Button is MouseButtons.Right or MouseButtons.Middle)
        {
            map.Drag(e.X - dragFrom.X, e.Y - dragFrom.Y);
            Invalidate();
        }
        dragFrom = e.Location;
    }

    /// <summary>Moves the square to the cell under the pointer, repainting only when it changes cell.</summary>
    private void PointAt(Point? p)
    {
        var before = map.CellAtPointer;
        map.Pointer = p;
        if (map.CellAtPointer != before) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        PointAt(null);
    }

    private static int Bit(MouseButtons b) => b == MouseButtons.Left ? 1 : b == MouseButtons.Right ? 2 : b == MouseButtons.Middle ? 4 : 0;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && stepper?.Press(e.Location, clock.Elapsed.TotalSeconds, EnterNumber) == true) { Invalidate(); return; }
        if (overlaid)
        {
            if (e.Button == MouseButtons.Left && hud.SwitchAt(e.Location) is var which && which >= 0)
            {
                if (which == 0) map.ShowOre = !map.ShowOre;
                else if (which == 1) map.ShowFuel = !map.ShowFuel;
                else if (which == 2) map.ShowRange = !map.ShowRange;
                else map.ShowPower = !map.ShowPower;
                onSwitch = true;
                map.Refresh();
                Invalidate();
                return;
            }
            if (e.Button == MouseButtons.Left && hud.ZoomAt(e.Location) is var level && level >= 0)
            {
                map.Magnify(Ui.SwitchPanel.NextZoom(map.Magnification, level == 0 ? -1 : 1));
                onSwitch = true;
                Invalidate();
                return;
            }
            bool panel = hud.ToGame(e.Location, out var game);
            if (panel && hud.State == Ui.GameScreen.Main && e.Button == MouseButtons.Left && Ui.Hud.ArrowAt(game) is { IsEmpty: false } way)
            {
                // The full map does its own scrolling: three cells at once, then on while held.
                scrolling = way;
                scrollingSince = clock.Elapsed.TotalSeconds;
                map.Scroll(way, 48);
                Invalidate();
                return;
            }
            if (panel || hud.State == Ui.GameScreen.Popup)
            {
                onPanel = true;
                pressedInGame = clock.Elapsed.TotalSeconds;
                buttons |= Bit(e.Button);
                SendToGame(game);
                return;
            }
            dragFrom = pressedAt = e.Location;
            clicking = e.Button is MouseButtons.Left or MouseButtons.Right;
            selecting = e.Button == MouseButtons.Left;
            if (e.Button == MouseButtons.Middle && ModifierKeys.HasFlag(Keys.Control)) { map.ShowAll(); Invalidate(); }
            return;
        }
        if (e.Button == MouseButtons.Middle && ModifierKeys.HasFlag(Keys.Control)) { zoom = 1; pan = default; Invalidate(); return; }
        if (InIntro) { Send(Keys.Space, true); return; }
        pressedInGame = clock.Elapsed.TotalSeconds;
        buttons |= Bit(e.Button);
        SendMouse(e.Location);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (InIntro) { Send(Keys.Space, false); return; }
        if (onSwitch) { onSwitch = false; return; }
        if (!scrolling.IsEmpty) { scrolling = Point.Empty; return; }
        if (stepper?.Release() == true) { Invalidate(); return; }
        if (!overlaid || onPanel)
        {
            // A press and release between two ticks would go unseen by the game: hold it a moment.
            int bit = Bit(e.Button);
            var at = e.Location;
            bool classicScreen = !overlaid;
            void LetGo()
            {
                buttons &= ~bit;
                if (classicScreen) SendMouse(at);
                else
                {
                    hud.ToGame(at, out var game);
                    SendToGame(game);
                }
                if (buttons == 0) onPanel = false;
            }
            double due = pressedInGame + 0.1;
            if (clock.Elapsed.TotalSeconds >= due) LetGo();
            else later.Enqueue((due, LetGo));
            return;
        }
        bool add = ModifierKeys.HasFlag(Keys.Shift);
        if (e.Button == MouseButtons.Left && selecting)
        {
            bool unit = clicking && map.IsUnitAt(e.Location);
            map.Select(clicking ? new Rectangle(e.Location, Size.Empty) : map.Box, add);
            bool slipped = !clicking && map.Units.Any == false
                && Math.Abs(e.X - pressedAt.X) < 3 * Slip && Math.Abs(e.Y - pressedAt.Y) < 3 * Slip;
            if (clicking && !unit && !add) ClickInGame(e.Location, 1);
            else if (slipped && !add) ClickInGame(pressedAt, 1);
        }
        else if (e.Button == MouseButtons.Right && clicking)
        {
            if (map.Units.Any) map.Order(e.Location, add);
            else ClickInGame(e.Location, 2);
        }
        map.Box = Rectangle.Empty;
        clicking = selecting = false;
        Invalidate();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (overlaid) { map.Zoom(e.Location, Math.Sign(e.Delta)); Invalidate(); return; }
        var f = Fraction(e.Location);
        float before = zoom;
        zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.25f : 0.8f), 1, 6);
        pan = new PointF(
            Math.Clamp(pan.X + f.X / before - f.X / zoom, 0, 1 - 1 / zoom),
            Math.Clamp(pan.Y + f.Y / before - f.Y / zoom, 0, 1 - 1 / zoom));
        Invalidate();
        SendMouse(e.Location);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F10)
        {
            sound.UseAmiga = !sound.UseAmiga;
            SetTitle();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F3)
        {
            fast = !fast;
            SetTitle();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F4)
        {
            moneyCheat = !moneyCheat;
            SetTitle();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F5)
        {
            sound.Reverb = !sound.Reverb;
            SetTitle();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F6)
        {
            sound.Sequence = !sound.Sequence;
            SetTitle();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F7)
        {
            map.Effects = !map.Effects;
            Invalidate();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F8)
        {
            smoothing = !smoothing;
            map.Smooth = smoothing;
            if (Smoothed) smooth.Update(frame);
            smoothedAt = 0;
            SetTitle();
            Invalidate();
            e.Handled = e.SuppressKeyPress = true;
            return;
        }
        if (e.KeyCode == Keys.F11) { ToggleFullScreen(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F9)
        {
            classic = !classic;
            buttons = 0;
            onPanel = false;
        }
        else if (!overlaid || hud.State != Ui.GameScreen.Main || machine.Numbers.Active || !MapKey(e)) Send(e.KeyCode, true);   // in a game window, digits are for its number boxes
        e.Handled = e.SuppressKeyPress = true;
    }

    /// <summary>The map's own keys; false for one that belongs to the game.</summary>
    private bool MapKey(KeyEventArgs e)
    {
        const int Step = 120;
        if (e.KeyCode is >= Keys.D1 and <= Keys.D9)
        {
            if (e.Control) map.Units.Store(e.KeyCode - Keys.D0);
            else map.Units.Recall(e.KeyCode - Keys.D0);
        }
        else if (e.KeyCode == Keys.S && map.Units.Any) map.Units.Stop();
        else if (e.KeyCode == Keys.Escape && map.Units.Any) map.Units.Clear();
        else if (e.KeyCode == Keys.Left) map.Drag(Step, 0);
        else if (e.KeyCode == Keys.Right) map.Drag(-Step, 0);
        else if (e.KeyCode == Keys.Up) map.Drag(0, Step);
        else if (e.KeyCode == Keys.Down) map.Drag(0, -Step);
        else return false;
        Invalidate();
        return true;
    }

    protected override void OnKeyUp(KeyEventArgs e) => Send(e.KeyCode, false);

    protected override bool IsInputKey(Keys keyData) => true;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    private void Send(Keys key, bool down)
    {
        if (key is >= Keys.NumPad0 and <= Keys.NumPad9) key = Keys.D0 + (key - Keys.NumPad0);   // the game knows the top row
        byte scan = (byte)MapVirtualKey((uint)key, 0);
        if (scan == 0 || scan >= 0x80) return;
        char ascii = (char)MapVirtualKey((uint)key, 2);
        if (key == Keys.Enter) ascii = '\r';
        machine.Key(scan, char.ToLowerInvariant(ascii), down);
    }

    private void ToggleFullScreen()
    {
        if (FormBorderStyle != FormBorderStyle.None)
        {
            borderBefore = FormBorderStyle;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
        }
        else
        {
            FormBorderStyle = borderBefore;
            WindowState = FormWindowState.Normal;
        }
    }
}
