using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Utopia.Effects;
using Utopia.Scaling;

namespace Utopia.Map;

/// <summary>
/// The full-window map: any window size, zoom from the whole map to close up, drag to move.
/// It shows the running game's map and redraws when that changes.
/// </summary>
internal sealed class MapView : IDisposable
{
    private const float MaxZoom = 8;

    private readonly Machine machine;
    private readonly GameMap map;
    private readonly MapEffects effects;
    private readonly Shaders shaders = new();
    private readonly ushort[] depth = new ushort[MapRenderer.WorldWidth * MapRenderer.WorldHeight];
    private readonly Teleports teleports;
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
    private Bitmap under, frame;               // the window's picture without and with effects
    private (PointF, float, Size, long, bool) underIs;
    private readonly uint[] pixels = new uint[MapRenderer.WorldWidth * MapRenderer.WorldHeight];
    private readonly Bitmap world = new(MapRenderer.WorldWidth, MapRenderer.WorldHeight, PixelFormat.Format32bppPArgb);
    private SmoothTiles smoothTiles, closeTiles;     // three times enlarged, and nine for looking closely
    private const float CloseZoom = 3.5f;
    private int Passes => zoom > CloseZoom ? 2 : 1;
    private Commander commander;
    private long drawn;
    private (int Column, int Row) view;
    private float zoom = 2;                    // window pixels per art pixel
    private PointF centre;                     // the map point shown in the middle of the window
    private Size window = new(1, 1);

    public MapView(Machine machine, Teleports teleports = null)
    {
        this.teleports = teleports;
        this.machine = machine;
        map = new GameMap(machine);
        effects = new MapEffects(map);
        machine.Shot = (attacker, target, damage) => effects.Shot(attacker, target, damage, Now);
    }

    private double Now => FixedTime ?? clock.Elapsed.TotalSeconds;

    /// <summary>Holds the effects at one moment, for test pictures.</summary>
    public double? FixedTime { get; set; }

    /// <summary>Lights, shots, explosions and the like.</summary>
    public bool Effects { get; set; } = true;

    public bool Available => map.IsLoaded;

    /// <summary>Outline the part of the map the game's screen is showing.</summary>
    public bool Outline { get; set; } = true;

    /// <summary>Where to put messages, down from the top of the window.</summary>
    public int MessageTop { get; set; } = 8;

    private long ownMove = long.MinValue / 2;  // when the game's view was last moved from here

    /// <summary>The cell under the pointer as a point of the map, if there is one.</summary>
    public bool CellPoint(Point pointer, out PointF at)
    {
        at = OnMap(pointer);
        var (column, row) = MapRenderer.CellAt(at.X, at.Y);
        return column >= 0 && column < GameMap.Columns && row >= 0 && row < GameMap.Rows;
    }

    /// <summary>Scrolls the game's view so that a point of the map is in the middle of it.</summary>
    public void Bring(PointF at)
    {
        var (column, row) = MapRenderer.CellAt(at.X, at.Y);
        map.MoveView(column, row);
        ownMove = clock.ElapsedMilliseconds;
    }

    /// <summary>Where a point of the map is on the game's 320 x 200 screen.</summary>
    public PointF OnGameScreen(PointF at)
    {
        var (column, row) = map.View;
        var (x, bottom) = MapRenderer.Position(column, row);
        return new PointF(at.X - (x - 112), at.Y - (bottom - 38));
    }

    /// <summary>The game has scrolled itself (its radar, or a message's place): show the same place.</summary>
    private void Follow((int Column, int Row) looking)
    {
        if (clock.ElapsedMilliseconds - ownMove < 700 || view == default) return;
        var (x, bottom) = MapRenderer.Position(looking.Column + 4, looking.Row + 4);
        centre = new PointF(x + MapRenderer.HalfWidth, bottom);
        Limit();
    }

    private HashSet<int> colony = [];          // the cells built on, when last looked

    /// <summary>
    /// When a different colony appears (a scenario or saved game has been loaded), puts it in the middle.
    /// The game itself starts every scenario at the same place, wherever the base is.
    /// </summary>
    public void FindColony()
    {
        var cells = map.BuildingCells().ToHashSet();
        if (cells.Count == 0) return;
        bool different = colony.Count == 0 || cells.Count(colony.Contains) * 2 < Math.Min(cells.Count, colony.Count);
        colony = cells;
        if (!different) return;

        // The middle one each way, so that an outlying mine does not pull the view off the base.
        var columns = cells.Select(c => c % GameMap.Columns).Order().ToList();
        var rows = cells.Select(c => c / GameMap.Columns).Order().ToList();
        int column = columns[columns.Count / 2], row = rows[rows.Count / 2];
        var (x, bottom) = MapRenderer.Position(column, row);
        centre = new PointF(x + MapRenderer.HalfWidth, bottom);
        Limit();
        map.MoveView(column, row);
        ownMove = clock.ElapsedMilliseconds;
    }

    /// <summary>Scrolls a number of art pixels the way a scroll button points (each of x and y -1 or 1).</summary>
    public void Scroll(Point way, float distance) =>
        Drag((int)MathF.Round(-way.X * distance * zoom), (int)MathF.Round(-way.Y * distance / 2 * zoom));

    public Commander Units => commander ??= new Commander(map);

    /// <summary>The selection box being dragged, in window pixels.</summary>
    public Rectangle Box { get; set; }

    /// <summary>Smooth the art with ScaleFX when close up.</summary>
    public bool Smooth { get; set; } = true;

    /// <summary>Set by Paint when more smoothing is waiting to be done.</summary>
    public bool Unfinished { get; private set; }

    /// <summary>Starts close up on the part of the map the game is looking at.</summary>
    public void Open(Size size)
    {
        window = size;
        effects.Forget();
        var (column, row) = map.View;
        var (x, bottom) = MapRenderer.Position(column + 4, row + 4);
        centre = new PointF(x + MapRenderer.HalfWidth, bottom);
        zoom = Math.Max(3, FitZoom);
        Limit();
    }

    // The patch of map drawn over the cell under the pointer, and what it was made for.
    private const int PatchWidth = 48, PatchHeight = 80, PatchSide = 8;   // the tallest tile, and art round it to smooth with
    private uint[] marked;                                     // the whole map with the square in that cell's place
    private Bitmap patch;
    private ((int Column, int Row) Cell, long Drawn, int Factor) patchIs;
    private ScaleFx patchScaler;

    /// <summary>Where the pointer is over the map, in window pixels: the cell there is marked.</summary>
    public Point? Pointer { get; set; }

    /// <summary>The cell the pointer is over, if any.</summary>
    public (int Column, int Row)? CellAtPointer => Pointer is Point p && CellPoint(p, out var at) ? MapRenderer.CellAt(at.X, at.Y) : null;

    /// <summary>
    /// The game's yellow square on the cell under the pointer. A building or tall scenery there is drawn
    /// see-through over it, so that both can be seen.
    /// </summary>
    private void PaintSquare(Graphics g, PointF from)
    {
        if (CellAtPointer is not var (column, row)) return;
        int passes = Smooth && zoom >= 1.5f ? Passes : 0;
        int factor = passes == 0 ? 1 : passes == 1 ? ScaleFx.Factor : ScaleFx.Factor * ScaleFx.Factor;
        var (x, bottom) = MapRenderer.Position(column, row);
        int left = x - PatchSide, top = bottom + 1 + PatchSide - PatchHeight;
        var wanted = ((column, row), drawn, factor);
        if (patch == null || patchIs != wanted)
        {
            patchIs = wanted;
            MakePatch(column, row, left, top, passes, factor);
        }
        g.InterpolationMode = passes == 0 ? InterpolationMode.NearestNeighbor
            : zoom < factor ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.DrawImage(patch, (left - from.X) * zoom, (top - from.Y) * zoom, PatchWidth * zoom, PatchHeight * zoom);
    }

    private void MakePatch(int column, int row, int left, int top, int passes, int factor)
    {
        marked ??= new uint[pixels.Length];
        map.DrawWithSquare(column, row, marked);
        bool standing = map.StandsUp(column, row);

        var whole = new uint[PatchWidth * PatchHeight];
        var shown = new uint[whole.Length];
        for (int y = 0; y < PatchHeight; y++)
            for (int x = 0; x < PatchWidth; x++)
            {
                int wx = Math.Clamp(left + x, 0, MapRenderer.WorldWidth - 1), wy = Math.Clamp(top + y, 0, MapRenderer.WorldHeight - 1);
                int at = wy * MapRenderer.WorldWidth + wx, i = y * PatchWidth + x;
                uint was = pixels[at], square = marked[at];
                whole[i] = was;
                // Half and half of each colour, where there is a building to show through.
                shown[i] = was == square ? was : standing ? 0xFF000000 | ((was & 0xFEFEFE) >> 1) + ((square & 0xFEFEFE) >> 1) : square;
            }

        // Smooth the picture with and without the square, and keep what differs: the outline is then as
        // smooth as the rest of the art.
        var before = Enlarge(whole, passes, factor);
        var after = Enlarge(shown, passes, factor);
        for (int i = 0; i < after.Length; i++) after[i] = after[i] == before[i] ? 0 : after[i] | 0xFF000000;
        patch?.Dispose();
        patch = new Bitmap(PatchWidth * factor, PatchHeight * factor, PixelFormat.Format32bppPArgb);
        Screen_.Fill(patch, after);
    }

    private uint[] Enlarge(uint[] art, int passes, int factor)
    {
        if (passes == 0) return art;
        var large = new uint[art.Length * factor * factor];
        var between = passes == 2 ? new uint[art.Length * ScaleFx.Factor * ScaleFx.Factor] : null;
        (patchScaler ??= new ScaleFx()).Scale(art, PatchWidth, PatchHeight, large, passes, between);
        return large;
    }

    /// <summary>Redraws the map picture if the game has changed it. True if the window needs repainting.</summary>
    public bool Refresh()
    {
        long now = map.Fingerprint();
        var looking = map.View;
        if (now == drawn && looking == view) return false;
        if (looking != view) Follow(looking);
        if (now != drawn)
        {
            MapRenderer.DrawAll(map, pixels, depth);
            Screen_.Fill(world, pixels);
            smoothTiles?.Changed();
            closeTiles?.Changed();
            effects.Watch(Now);
        }
        drawn = now;
        view = looking;
        return true;
    }

    public void Resize(Size size) { window = size; Limit(); }

    private float FitZoom => Math.Min((float)window.Width / world.Width, (float)window.Height / world.Height);

    private PointF TopLeft => new(centre.X - window.Width / zoom / 2, centre.Y - window.Height / zoom / 2);

    /// <summary>Zooms in (positive) or out, keeping the point under the pointer still.</summary>
    public void Zoom(Point pointer, int steps)
    {
        var at = new PointF(TopLeft.X + pointer.X / zoom, TopLeft.Y + pointer.Y / zoom);
        zoom = Math.Clamp(zoom * MathF.Pow(1.25f, steps), FitZoom, Math.Max(MaxZoom, FitZoom));
        centre = new PointF(at.X - (pointer.X - window.Width / 2f) / zoom, at.Y - (pointer.Y - window.Height / 2f) / zoom);
        Limit();
    }

    /// <summary>Moves the map with the pointer, by a distance in window pixels.</summary>
    public void Drag(int dx, int dy)
    {
        centre = new PointF(centre.X - dx / zoom, centre.Y - dy / zoom);
        Limit();
    }

    /// <summary>Scrolls the game's own view to the cell under the pointer. False if that is off the map.</summary>
    public bool MoveGameView(Point pointer)
    {
        var (column, row) = CellUnder(pointer);
        if (column < 0 || column >= GameMap.Columns || row < 0 || row >= GameMap.Rows) return false;
        map.MoveView(column, row);
        return true;
    }

    /// <summary>The point of the whole-map picture under the pointer.</summary>
    private PointF OnMap(Point pointer) => new(TopLeft.X + pointer.X / zoom, TopLeft.Y + pointer.Y / zoom);

    private (int Column, int Row) CellUnder(Point pointer)
    {
        var at = OnMap(pointer);
        return MapRenderer.CellAt(at.X, at.Y);
    }

    /// <summary>Selects the units in a box of the window, or the one clicked if the box is empty.</summary>
    public void Select(Rectangle box, bool add)
    {
        var corner = OnMap(box.Location);
        Units.Select(new RectangleF(corner.X, corner.Y, box.Width / zoom, box.Height / zoom), add);
    }

    public bool IsUnitAt(Point pointer) => Units.IsUnitAt(OnMap(pointer));

    /// <summary>Sends the selected units to the cell under the pointer.</summary>
    public void Order(Point pointer, bool hover)
    {
        if (Units.EnemyAt(OnMap(pointer)) is Enemy enemy) { Units.Attack(enemy); return; }
        var (column, row) = CellUnder(pointer);
        if (column < 0 || column >= GameMap.Columns || row < 0 || row >= GameMap.Rows) return;
        Units.Move(column - 1, row - 1, hover);          // unit records count from inside the border
    }

    /// <summary>Sets off sample effects in the middle of the window, for test pictures.</summary>
    public void Demonstrate() => effects.Demonstrate(new PointF(centre.X, centre.Y), Now);

    public void ShowAll()
    {
        zoom = FitZoom;
        Limit();
    }

    /// <summary>Keeps the map filling the window, or centred along a side where it is smaller than that.</summary>
    private void Limit()
    {
        zoom = Math.Clamp(zoom, FitZoom, Math.Max(MaxZoom, FitZoom));
        static float Along(float value, float shown, float size) =>
            shown >= size ? size / 2 : Math.Clamp(value, shown / 2, size - shown / 2);
        centre = new PointF(Along(centre.X, window.Width / zoom, world.Width), Along(centre.Y, window.Height / zoom, world.Height));
    }

    public void Paint(Graphics g)
    {
        var from = TopLeft;
        var wanted = (from, zoom, window, drawn, Smooth);
        if (under == null || under.Size != window)
        {
            under?.Dispose();
            frame?.Dispose();
            under = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppPArgb);
            frame = new Bitmap(window.Width, window.Height, PixelFormat.Format32bppPArgb);
            shaders.Width = window.Width;
            shaders.Height = window.Height;
            shaders.Under = new int[window.Width * window.Height];
            shaders.Frame = new int[window.Width * window.Height];
            underIs = default;
        }

        // The map itself is only redrawn when it or the view changes; effects go over it every time.
        if (wanted != underIs || Unfinished)
        {
            using (var picture = Graphics.FromImage(under)) PaintMap(picture, from);
            underIs = wanted;
            Copy(under, shaders.Under, toBitmap: false);
        }

        g.PixelOffsetMode = PixelOffsetMode.Half;
        if (Effects)
        {
            shaders.Under.CopyTo(shaders.Frame, 0);
            (shaders.Depth, shaders.DepthWidth, shaders.From, shaders.Zoom) = (depth, MapRenderer.WorldWidth, from, zoom);
            effects.Render(shaders, from, zoom, Now);
            if (teleports?.Active == true) teleports.Render(shaders, from, zoom);
            Copy(frame, shaders.Frame, toBitmap: true);
        }
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.DrawImage(Effects ? frame : under, new Rectangle(Point.Empty, window));
        g.CompositingMode = CompositingMode.SourceOver;
        PaintMarks(g, from);
    }

    private static void Copy(Bitmap bitmap, int[] pixels, bool toBitmap)
    {
        var data = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size),
            toBitmap ? ImageLockMode.WriteOnly : ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
        if (toBitmap) Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
        else Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        bitmap.UnlockBits(data);
    }

    private void PaintMap(Graphics g, PointF from)
    {
        // Sharp pixels close up; smoothed when shrinking, so the ground does not shimmer.
        g.InterpolationMode = zoom >= 1.5f ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.Clear(Color.Black);
        var whole = new RectangleF(-from.X * zoom, -from.Y * zoom, world.Width * zoom, world.Height * zoom);
        bool smoothed = Smooth && zoom >= 1.5f;
        g.DrawImage(world, whole);
        Unfinished = false;
        if (smoothed)
        {
            // Enlarged by more than the zoom, then shrunk to fit the window, which antialiases the edges.
            var tiles = Passes == 1 ? smoothTiles ??= new SmoothTiles(pixels, 256, 1) : closeTiles ??= new SmoothTiles(pixels, 64, 2);
            g.InterpolationMode = zoom < tiles.Factor ? InterpolationMode.HighQualityBilinear : InterpolationMode.Bilinear;
            Unfinished = !tiles.Paint(g, from, zoom, window);
        }

    }

    /// <summary>The outline of the game's view, the selection and the message, over everything.</summary>
    private void PaintMarks(Graphics g, PointF from)
    {
        PaintSquare(g, from);
        // Outline the 8 x 8 area the game's own screen is showing.
        PointF Corner(int columns, int rows)
        {
            var (x, bottom) = MapRenderer.Position(view.Column + columns, view.Row + rows);
            return new PointF((x + MapRenderer.HalfWidth - from.X) * zoom, (bottom + 1 - 2 * MapRenderer.HalfHeight - from.Y) * zoom);
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(200, Color.Yellow), 1.5f);
        if (Outline) g.DrawPolygon(pen, [Corner(0, 0), Corner(8, 0), Corner(8, 8), Corner(0, 8)]);

        Units.Paint(g, from, zoom);
        g.SmoothingMode = SmoothingMode.None;
        if (!Box.IsEmpty)
        {
            using var fill = new SolidBrush(Color.FromArgb(40, Color.Lime));
            g.FillRectangle(fill, Box);
            g.DrawRectangle(Pens.Lime, Box);
        }
        if (Units.Message != null)
        {
            using var font = new Font("Segoe UI", 12);
            g.FillRectangle(Brushes.Black, 8, MessageTop, g.MeasureString(Units.Message, font).Width + 8, font.Height + 4);
            g.DrawString(Units.Message, font, Brushes.White, 12, MessageTop + 2);
        }
    }

    public void Dispose()
    {
        machine.Shot = null;
        smoothTiles?.Dispose();
        closeTiles?.Dispose();
        under?.Dispose();
        frame?.Dispose();
        patch?.Dispose();
        world.Dispose();
    }
}
