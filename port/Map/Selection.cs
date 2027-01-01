namespace Utopia.Map;

/// <summary>The square that marks a cell: the one the game flashes on its own screen.</summary>
internal sealed partial class GameMap
{
    private const int SelectionTile = 58;       // the yellow diamond the game draws in a selected cell's place

    /// <summary>A building or tall scenery, which is shown see-through over the square.</summary>
    public bool StandsUp(int column, int row)
    {
        int tile = Tile(column, row);
        return tile < BuildingTiles || !IsFlat(tile);
    }

    /// <summary>
    /// Draws the whole map as it would be with the square in this cell's place. The cell is changed only
    /// while drawing, between the game's instructions, and then put back.
    /// </summary>
    public void DrawWithSquare(int column, int row, uint[] target, ushort[] owner)
    {
        int at = CellBase + row * RowBytes + column * 2;
        byte low = Ram[at], high = Ram[at + 1];
        int word = (high << 8 | low) & ~0x3FF | (SelectionTile + 1);
        Ram[at] = (byte)word;
        Ram[at + 1] = (byte)(word >> 8);
        MapRenderer.DrawAll(this, target, null, owner);
        Ram[at] = low;
        Ram[at + 1] = high;
    }
}
