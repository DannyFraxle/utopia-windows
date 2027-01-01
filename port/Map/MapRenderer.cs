namespace Utopia.Map;

/// <summary>
/// Draws the isometric map at the original art size, any part of it or all of it.
/// A cell one column along is 16 right and 8 down; one row along is 16 left and 8 down.
/// </summary>
internal static class MapRenderer
{
    public const int TileWidth = 32, HalfWidth = 16, HalfHeight = 8;
    private const int Headroom = 40;                   // room above the top cell for tall buildings

    public const int WorldWidth = (GameMap.Columns - 1 + GameMap.Rows - 1) * HalfWidth + TileWidth;
    public const int WorldHeight = (GameMap.Columns - 1 + GameMap.Rows - 1) * HalfHeight + Headroom + 1;

    /// <summary>Left edge and bottom pixel row of a cell's tile in the whole-map picture.</summary>
    public static (int X, int Bottom) Position(int column, int row) =>
        ((column - row + GameMap.Rows - 1) * HalfWidth, (column + row) * HalfHeight + Headroom);

    /// <summary>The cell whose ground diamond covers a point of the whole-map picture.</summary>
    public static (int Column, int Row) CellAt(float x, float y)
    {
        float across = (x - HalfWidth) / HalfWidth - (GameMap.Rows - 1);        // column - row
        float down = (y - Headroom + HalfHeight - 1) / HalfHeight;              // column + row
        return ((int)MathF.Floor((down + across) / 2 + 0.5f), (int)MathF.Floor((down - across) / 2 + 0.5f));
    }

    /// <summary>
    /// The whole map, WorldWidth x WorldHeight pixels. depth, if given, gets how near the front each pixel's
    /// picture stands (column + row of its cell), and 0 for ground, which can hide nothing behind it.
    /// </summary>
    public static void DrawAll(GameMap map, uint[] target, ushort[] depth = null, ushort[] owner = null)
    {
        Array.Fill(target, 0xFF000000u);
        if (depth != null) Array.Clear(depth);
        if (owner != null) Array.Clear(owner);
        var (x, bottom) = Position(0, 0);
        Draw(map, target, WorldWidth, WorldHeight, 0, 0, GameMap.Columns, GameMap.Rows, x, bottom, depth, owner);
    }

    /// <summary>
    /// A block of cells and what is moving on them. x and bottom place the block's first cell.
    /// </summary>
    public static void Draw(GameMap map, uint[] target, int width, int height,
        int firstColumn, int firstRow, int columns, int rows, int x, int bottom, ushort[] depth = null, ushort[] owner = null)
    {
        var (inMap, onTop) = map.Movers();
        // Like the game, each mover is drawn just after its own cell, so nearer tiles can hide it.
        var standing = inMap.ToLookup(m => (m.Column + 1, m.Row + 1));      // lists count from inside the border
        var early = new HashSet<(int, int)>();

        void Ground(int column, int row)
        {
            int tile = map.Tile(firstColumn + column, firstRow + row);
            DrawTile(map, tile, target, width, height,
                x + (column - row) * HalfWidth, bottom + (column + row) * HalfHeight,
                depth, depth == null || map.IsFlat(tile) ? 0 : firstColumn + column + firstRow + row,
                owner, (firstRow + row) * GameMap.Columns + firstColumn + column);
        }

        void Place(Mover m)
        {
            int column = m.Column + 1 - firstColumn, row = m.Row + 1 - firstRow;
            if ((uint)column >= (uint)columns || (uint)row >= (uint)rows) return;

            // A unit part way into a neighbour needs that flat ground under it, not drawn over it afterwards.
            foreach (var (dc, dr) in Ahead[m.Leaving])
            {
                int c = column + dc, r = row + dr;
                if ((uint)c >= (uint)columns || (uint)r >= (uint)rows || !map.IsFlat(map.Tile(firstColumn + c, firstRow + r))) continue;
                Ground(c, r);
                early.Add((c, r));
            }
            DrawPicture(map.Colours, map.Picture(m), 0, m.Height, target, width, height,
                x + (column - row) * HalfWidth + m.DX, bottom + (column + row) * HalfHeight + m.DY,
                depth, m.Column + m.Row + 2, owner, (m.Row + 1) * GameMap.Columns + m.Column + 1);
        }

        // Back to front: one diagonal of cells after another, so nearer tiles cover farther ones.
        for (int diagonal = 0; diagonal <= columns + rows - 2; diagonal++)
            for (int row = Math.Max(0, diagonal - columns + 1); row <= Math.Min(diagonal, rows - 1); row++)
            {
                int column = diagonal - row;
                if (!early.Contains((column, row))) Ground(column, row);
                foreach (var mover in standing[(firstColumn + column, firstRow + row)]) Place(mover);
            }

        foreach (var mover in onTop) Place(mover);
    }

    /// <summary>The neighbours a ground unit is moving onto, by the direction it faces (columns, rows).</summary>
    private static readonly (int, int)[][] Ahead =
    [
        [], [(1, -1), (1, 0)], [(1, 0)], [(1, 0), (0, 1), (1, 1)], [(0, 1)], [(0, 1)],
    ];

    internal static void DrawTile(GameMap map, int tile, uint[] target, int width, int height, int x, int bottom,
        ushort[] depth = null, int level = 0, ushort[] owner = null, int cell = 0)
    {
        if (map.TryGetPicture(tile, out byte paletteBase, out int rows, out var pixels))
            DrawPicture(map.Colours, pixels, paletteBase, rows, target, width, height, x, bottom, depth, level, owner, cell);
    }

    /// <summary>A 32 pixel wide, four-bit picture whose rows run upwards from the bottom.</summary>
    private static void DrawPicture(uint[] colours, ReadOnlySpan<byte> pixels, byte paletteBase, int rows,
        uint[] target, int width, int height, int x, int bottom, ushort[] depth, int level, ushort[] owner, int cell)
    {
        void Put(int to, int colour)
        {
            target[to] = colours[(byte)(paletteBase + colour)];
            if (depth != null) depth[to] = (ushort)level;
            if (owner != null) owner[to] = (ushort)cell;          // 0, the corner cell, is never shaded
        }

        for (int line = 0; line < rows; line++)
        {
            int y = bottom - line;
            if (y < 0 || y >= height) continue;
            for (int i = 0; i < 16; i++)
            {
                int pair = pixels[line * 16 + i];
                int at = x + i * 2;
                if (pair >> 4 != 0 && (uint)at < (uint)width)
                    Put(y * width + at, pair >> 4);
                if ((pair & 15) != 0 && (uint)(at + 1) < (uint)width)
                    Put(y * width + at + 1, pair & 15);
            }
        }
    }
}
