namespace Utopia.Map;

/// <summary>What the effects need to know about the map and the things on it.</summary>
internal sealed partial class GameMap
{
    private bool IsFlying(int slot) => slot >= AlienCraft && slot < Aliens || slot >= Craft && slot < Tanks;

    public bool IsAlien(int slot) => slot >= AlienCraft && slot < Craft;

    public bool IsTankSlot(int slot) => slot >= Tanks;

    public int HitPoints(int slot) => Ram[Data + slot + 8];

    /// <summary>The middle of whatever is in a record, in whole-map pixels.</summary>
    public PointF Middle(int slot)
    {
        int at = Data + slot;
        var (x, bottom) = MapRenderer.Position(Ram[at + 1] + 1, Ram[at + 2] + 1);
        int altitude = IsFlying(slot) ? (sbyte)Ram[at + 16] : 0;
        return new PointF(x + (sbyte)Ram[at + 3] + 16, bottom + (sbyte)Ram[at + 4] - altitude - 8);
    }

    /// <summary>Cells with a building or fitting on them, as row x Columns + column.</summary>
    public IEnumerable<int> BuildingCells()
    {
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
                if (Tile(column, row) < BuildingTiles) yield return row * Columns + column;
    }

    public int CellsHash()
    {
        var hash = new HashCode();
        hash.AddBytes(Ram.AsSpan(CellBase, RowBytes * Rows));
        return hash.ToHashCode();
    }

    /// <summary>Where the scenery can glow, found by colour: yellow lamps on buildings and pink crystals.</summary>
    public (List<(PointF At, int Level)> Lamps, List<(PointF At, int Level)> Gems) Emitters()
    {
        var lamps = new List<(PointF, int)>();
        var gems = new List<(PointF, int)>();
        var tiles = new Dictionary<int, (List<Point> Lamps, List<Point> Gems)>();
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
            {
                int tile = Tile(column, row);
                if (!tiles.TryGetValue(tile, out var found)) tiles[tile] = found = Examine(tile);
                var (x, bottom) = MapRenderer.Position(column, row);
                foreach (var p in found.Lamps) lamps.Add((new PointF(x + p.X + 0.5f, bottom - p.Y + 0.5f), column + row));
                foreach (var p in found.Gems) gems.Add((new PointF(x + p.X + 0.5f, bottom - p.Y + 0.5f), column + row));
            }
        return (lamps, gems);
    }

    // The four quarters of the landing pad: its painted lines are yellow too, but they are not lamps.
    private static bool IsLandingPad(int tile) => tile is >= 71 and <= 74;

    private (List<Point>, List<Point>) Examine(int tile)
    {
        var lamps = new List<Point>();
        var gems = new List<Point>();
        if (!TryGetPicture(tile, out byte paletteBase, out int height, out var pixels)) return (lamps, gems);
        int pink = 0;
        for (int line = 0; line < height; line++)
            for (int x = 0; x < 32; x++)
            {
                int nibble = x % 2 == 0 ? pixels[line * 16 + x / 2] >> 4 : pixels[line * 16 + x / 2] & 15;
                if (nibble == 0) continue;
                uint c = Colours[(byte)(paletteBase + nibble)];
                int r = (int)(c >> 16 & 255), g = (int)(c >> 8 & 255), b = (int)(c & 255);
                if (tile < BuildingTiles && !IsLandingPad(tile) && r > 200 && g > 200 && b < 80) lamps.Add(new Point(x, line));
                if (tile >= BuildingTiles && r > 170 && b > 170 && g < 170 && pink++ % 5 == 0) gems.Add(new Point(x, line));
            }
        return (lamps, gems);
    }
}
