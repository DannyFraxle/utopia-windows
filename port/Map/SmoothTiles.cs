using Utopia.Scaling;

namespace Utopia.Map;

/// <summary>
/// The whole-map picture enlarged by ScaleFX, worked out in squares as they come into sight. A square
/// is redone only when its own part of the map changes, so a moving vehicle costs one or two squares.
/// size is the art pixels along a square; with two passes the art is enlarged nine times, not three.
/// </summary>
internal sealed class SmoothTiles(uint[] world, int size, int passes) : IDisposable
{
    private const int PerPaint = 12;           // new squares worked out before the window is shown again
    private const int MostKept = 96;           // squares held on to; those out of sight go first
    private const int Margin = 8;              // extra art scaled round it, so slopes carry across squares
    private const int Border = 1;              // of which this much is kept, for smooth drawing at the joins

    public int Factor { get; } = passes == 1 ? ScaleFx.Factor : ScaleFx.Factor * ScaleFx.Factor;
    private int Source => size + 2 * Margin;
    private int Kept => (size + 2 * Border) * Factor;

    private sealed class Square
    {
        public uint[] Pixels;                  // Kept x Kept, once worked out
        public int Version = -1;
        public int Hash;
    }

    private sealed class Worker(int source, int factor)
    {
        public readonly ScaleFx Scaler = new();
        public readonly uint[] In = new uint[source * source];
        public readonly uint[] Between = factor > ScaleFx.Factor ? new uint[source * source * ScaleFx.Factor * ScaleFx.Factor] : null;
        public readonly uint[] Out = new uint[source * source * factor * factor];
    }

    private readonly Dictionary<(int, int), Square> squares = [];
    private ThreadLocal<Worker> workers;
    private int version;

    /// <summary>The map picture has been redrawn.</summary>
    public void Changed() => version++;

    /// <summary>
    /// Fills a window's pixels with the map starting at 'from', at 'zoom' window pixels per art pixel.
    /// Squares not yet worked out show the plain art. False if there are still some: paint again.
    /// </summary>
    public bool Paint(int[] target, Size window, PointF from, float zoom)
    {
        int firstX = Math.Max(0, (int)(from.X / size)), firstY = Math.Max(0, (int)(from.Y / size));
        int lastX = Math.Min((MapRenderer.WorldWidth - 1) / size, (int)((from.X + window.Width / zoom) / size));
        int lastY = Math.Min((MapRenderer.WorldHeight - 1) / size, (int)((from.Y + window.Height / zoom) / size));

        var stale = new List<(int X, int Y, Square Square)>();
        for (int y = firstY; y <= lastY; y++)
            for (int x = firstX; x <= lastX; x++)
            {
                if (!squares.TryGetValue((x, y), out var square)) squares[(x, y)] = square = new Square();
                if (square.Version != version) stale.Add((x, y, square));
            }

        workers ??= new ThreadLocal<Worker>(() => new Worker(Source, Factor));
        if (squares.Count > MostKept)
            foreach (var key in squares.Keys.Where(k => k.Item1 < firstX || k.Item1 > lastX || k.Item2 < firstY || k.Item2 > lastY).ToList())
                squares.Remove(key);
        // Most stale squares turn out not to have changed, which is quick to see; only the rest count.
        Parallel.ForEach(stale, s => Compare(s.X, s.Y, s.Square));
        stale.RemoveAll(s => s.Square.Version == version);
        // Squares already on show are all brought up to date together, or an animation would reach one
        // part of the colony before another. Only squares coming into sight are spread over paints.
        var fresh = stale.Where(s => s.Square.Pixels == null).ToList();
        Parallel.ForEach(stale.Where(s => s.Square.Pixels != null).Concat(fresh.Take(PerPaint)), s => Scale(s.X, s.Y, s.Square));

        int columns = MapRenderer.WorldWidth / size + 1;
        var grid = new uint[columns * (MapRenderer.WorldHeight / size + 1)][];
        for (int y = firstY; y <= lastY; y++)
            for (int x = firstX; x <= lastX; x++)
                grid[y * columns + x] = squares[(x, y)].Pixels;

        Draw(target, window, from, zoom, grid, columns);
        return fresh.Count <= PerPaint;
    }

    /// <summary>Samples the squares into the window, blending between neighbours, on every core.</summary>
    private void Draw(int[] target, Size window, PointF from, float zoom, uint[][] grid, int columns)
    {
        int width = window.Width, factor = Factor, kept = Kept;

        // For each column of the window: the art column, its square, and where in that square (in 1/256ths).
        var art = new int[width];
        var across = new int[width];
        var at = new int[width];
        for (int x = 0; x < width; x++)
        {
            float a = from.X + (x + 0.5f) / zoom;
            if (a < 0 || a >= MapRenderer.WorldWidth) { art[x] = -1; continue; }
            art[x] = (int)a;
            across[x] = (int)a / size;
            at[x] = (int)(((a - across[x] * size + Border) * factor - 0.5f) * 256);
        }

        Parallel.For(0, window.Height, y =>
        {
            var line = target.AsSpan(y * width, width);
            float a = from.Y + (y + 0.5f) / zoom;
            if (a < 0 || a >= MapRenderer.WorldHeight) { line.Fill(unchecked((int)0xFF000000)); return; }
            int down = (int)a / size;
            int v = (int)(((a - down * size + Border) * factor - 0.5f) * 256);
            int row = (v >> 8) * kept, fy = v & 255;
            for (int x = 0; x < width; x++)
            {
                if (art[x] < 0) { line[x] = unchecked((int)0xFF000000); continue; }
                var square = grid[down * columns + across[x]];
                if (square == null) { line[x] = (int)world[(int)a * MapRenderer.WorldWidth + art[x]]; continue; }
                int i = row + (at[x] >> 8), fx = at[x] & 255;
                uint top = Mix(square[i], square[i + 1], fx), bottom = Mix(square[i + kept], square[i + kept + 1], fx);
                line[x] = (int)Mix(top, bottom, fy);
            }
        });
    }

    private static uint Mix(uint a, uint b, int t)
    {
        if (a == b) return a;
        uint u = (uint)t, s = 256 - u;
        return 0xFF000000 | ((a & 0xFF00FF) * s + (b & 0xFF00FF) * u >> 8 & 0xFF00FF) | ((a & 0xFF00) * s + (b & 0xFF00) * u >> 8 & 0xFF00);
    }

    /// <summary>Marks a square as up to date if its part of the map is as it was.</summary>
    private void Compare(int squareX, int squareY, Square square)
    {
        if (square.Pixels != null && Load(squareX, squareY, workers.Value) == square.Hash) square.Version = version;
    }

    /// <summary>Takes a square's part of the map, and says what it amounts to.</summary>
    private int Load(int squareX, int squareY, Worker worker)
    {
        for (int y = 0; y < Source; y++)
        {
            int fromY = Math.Clamp(squareY * size - Margin + y, 0, MapRenderer.WorldHeight - 1);
            for (int x = 0; x < Source; x++)
            {
                int fromX = Math.Clamp(squareX * size - Margin + x, 0, MapRenderer.WorldWidth - 1);
                worker.In[y * Source + x] = world[fromY * MapRenderer.WorldWidth + fromX];
            }
        }
        var code = new HashCode();
        code.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(worker.In.AsSpan()));
        return code.ToHashCode();
    }

    private void Scale(int squareX, int squareY, Square square)
    {
        var worker = workers.Value;
        square.Hash = Load(squareX, squareY, worker);
        square.Version = version;

        worker.Scaler.Scale(worker.In, Source, Source, worker.Out, passes, worker.Between);
        var kept = square.Pixels ?? new uint[Kept * Kept];
        int skip = (Margin - Border) * Factor, row = Source * Factor;
        for (int y = 0; y < Kept; y++)
            Array.Copy(worker.Out, (y + skip) * row + skip, kept, y * Kept, Kept);
        square.Pixels = kept;
    }

    public void Dispose() => workers?.Dispose();

    /// <summary>The map without ScaleFX: sharp close up, averaged when shrunk so the ground does not shimmer.</summary>
    public static void PaintPlain(uint[] world, int[] target, Size window, PointF from, float zoom)
    {
        int width = window.Width, n = zoom >= 1 ? 1 : Math.Min(4, (int)MathF.Ceiling(1 / zoom));
        var columns = new int[width * n];
        for (int x = 0; x < columns.Length; x++)
        {
            float a = from.X + (x + 0.5f) / (zoom * n);
            columns[x] = a < 0 || a >= MapRenderer.WorldWidth ? -1 : (int)a;
        }
        Parallel.For(0, window.Height, y =>
        {
            Span<int> rows = stackalloc int[4];
            for (int j = 0; j < n; j++)
            {
                float a = from.Y + (y * n + j + 0.5f) / (zoom * n);
                rows[j] = a < 0 || a >= MapRenderer.WorldHeight ? -1 : (int)a * MapRenderer.WorldWidth;
            }
            for (int x = 0; x < width; x++)
            {
                uint r = 0, g = 0, b = 0;
                for (int j = 0; j < n; j++)
                    for (int i = 0; i < n; i++)
                    {
                        int column = columns[x * n + i];
                        if (rows[j] < 0 || column < 0) continue;            // off the map is black
                        uint c = world[rows[j] + column];
                        r += c >> 16 & 255;
                        g += c >> 8 & 255;
                        b += c & 255;
                    }
                uint count = (uint)(n * n);
                target[y * width + x] = (int)(0xFF000000 | r / count << 16 | g / count << 8 | b / count);
            }
        });
    }
}
