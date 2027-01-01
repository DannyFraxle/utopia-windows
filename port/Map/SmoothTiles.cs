using System.Drawing.Imaging;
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
        public Bitmap Bitmap;
        public int Version = -1;
        public int Hash;
        public uint[] Fresh;                   // newly scaled pixels waiting to go into the bitmap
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
    /// Draws the part of the map starting at 'from', at 'zoom' window pixels per art pixel, over a plain
    /// drawing of it. False if some squares are still to be done: paint again for more of them.
    /// </summary>
    public bool Paint(Graphics g, PointF from, float zoom, Size window)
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
            {
                squares[key].Bitmap?.Dispose();
                squares.Remove(key);
            }
        Parallel.ForEach(stale.Take(PerPaint), s => Scale(s.X, s.Y, s.Square));

        for (int y = firstY; y <= lastY; y++)
            for (int x = firstX; x <= lastX; x++)
            {
                var square = squares[(x, y)];
                if (square.Fresh == null && square.Bitmap == null) continue;        // the plain drawing shows
                if (square.Fresh != null)
                {
                    square.Bitmap ??= new Bitmap(Kept, Kept, PixelFormat.Format32bppPArgb);
                    Screen_.Fill(square.Bitmap, square.Fresh);
                    square.Fresh = null;
                }
                // Whole window pixels, worked out from the same sums on both sides, leave no gaps.
                int left = (int)MathF.Round((x * size - from.X) * zoom), right = (int)MathF.Round(((x + 1) * size - from.X) * zoom);
                int top = (int)MathF.Round((y * size - from.Y) * zoom), bottom = (int)MathF.Round(((y + 1) * size - from.Y) * zoom);
                int inner = Border * Factor;
                g.DrawImage(square.Bitmap, Rectangle.FromLTRB(left, top, right, bottom),
                    new Rectangle(inner, inner, size * Factor, size * Factor), GraphicsUnit.Pixel);
            }
        return stale.Count <= PerPaint;
    }

    private void Scale(int squareX, int squareY, Square square)
    {
        var worker = workers.Value;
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
        int hash = code.ToHashCode();
        square.Version = version;
        if (square.Bitmap != null && hash == square.Hash) return;
        square.Hash = hash;

        worker.Scaler.Scale(worker.In, Source, Source, worker.Out, passes, worker.Between);
        var kept = new uint[Kept * Kept];
        int skip = (Margin - Border) * Factor, row = Source * Factor;
        for (int y = 0; y < Kept; y++)
            Array.Copy(worker.Out, (y + skip) * row + skip, kept, y * Kept, Kept);
        square.Fresh = kept;
    }

    public void Dispose()
    {
        foreach (var square in squares.Values) square.Bitmap?.Dispose();
        workers?.Dispose();
    }
}
