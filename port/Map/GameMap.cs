namespace Utopia.Map;

/// <summary>
/// The colony map and its tile pictures, read straight from the running game's memory.
///
/// The map is 102 x 77 cells of two bytes (the outermost ring is a border). The low ten bits of a
/// cell, less one, are its tile number. Tiles 0-94 are buildings and fittings (tileres.vgg); higher
/// numbers are the ground of the current planet (tilemars.vgg and friends, described by hdr*.dat).
/// </summary>
internal sealed partial class GameMap(Machine machine)
{
    public const int Columns = 102, Rows = 77;
    private const int RowBytes = Columns * 2;

    private const int Data = 0x142 * 16;               // the game's data segment
    public const int CellBase = Data + 0xB9DA;         // cell (0, 0)
    private const int ViewPointer = Data + 0xFD82;     // address of the top cell of the game's own 8x8 view

    private const int BuildingBank = 0x288D * 16, PlanetBank = 0x32FD * 16;
    private const int BuildingTiles = 95, PlanetTiles = 66;

    private const int ViewColumn = Data + 0x2CE9, ViewRow = Data + 0x2CEB;  // where the game's view is

    private byte[] Ram => machine.Ram;
    private int Word(int address) => Ram[address] | Ram[address + 1] << 8;

    /// <summary>The 256 colours the game is using now.</summary>
    public uint[] Colours => machine.Vga.Dac;

    /// <summary>True once a level has been loaded: the top row is all border cells.</summary>
    public bool IsLoaded
    {
        get
        {
            int border = 0;
            for (int column = 0; column < Columns; column++)
                if (Word(CellBase + column * 2) == 0x73FF || Word(CellBase - 1 + column * 2) == 0xFF73) border++;
            return border > Columns * 3 / 4;
        }
    }

    public int Tile(int column, int row) => (Word(CellBase + row * RowBytes + column * 2) - 1) & 0x3FF;

    /// <summary>The cell at the top corner of the game's own view.</summary>
    public (int Column, int Row) View
    {
        get
        {
            int offset = Data + Word(ViewPointer) - CellBase;
            if (offset < 0 || offset >= RowBytes * Rows) return (0, 0);
            return (offset % RowBytes / 2, offset / RowBytes);
        }
    }

    /// <summary>Scrolls the game's view so that a cell is in the middle of it.</summary>
    public void MoveView(int column, int row)
    {
        // The game stores a position one less than the top cell it shows, limited to 92 x 67.
        Store(ViewColumn, Math.Clamp(column - 4, 0, 0x5C));
        Store(ViewRow, Math.Clamp(row - 4, 0, 0x43));
    }

    private void Store(int address, int value)
    {
        Ram[address] = (byte)value;
        Ram[address + 1] = (byte)(value >> 8);
    }

    /// <summary>
    /// A tile picture: 32 pixels wide, four bits each, rows stored bottom first.
    /// Pixel value 0 is see-through; others are added to PaletteBase.
    /// </summary>
    public bool TryGetPicture(int tile, out byte paletteBase, out int height, out ReadOnlySpan<byte> pixels)
    {
        paletteBase = 0;
        height = 0;
        pixels = default;
        int bank, index;
        if (tile < BuildingTiles) { bank = BuildingBank; index = tile; }
        else if (tile < BuildingTiles + PlanetTiles) { bank = PlanetBank; index = tile - BuildingTiles; }
        else return false;

        int entry = bank + index * 8;
        paletteBase = Ram[entry];
        height = Word(entry + 2) + 1;
        int start = bank + Word(entry + 6);
        if (height > 64 || start + height * 16 > Ram.Length) return false;
        pixels = Ram.AsSpan(start, height * 16);
        return true;
    }

    /// <summary>Ground with nothing standing on it: no taller than a cell's diamond.</summary>
    public bool IsFlat(int tile) => TryGetPicture(tile, out _, out int height, out _) && height <= 17;

    /// <summary>A number that changes whenever the map or the colours do.</summary>
    public long Fingerprint()
    {
        var hash = new HashCode();
        hash.AddBytes(Ram.AsSpan(CellBase, RowBytes * Rows));
        HashMovers(ref hash);
        hash.AddBytes(System.Runtime.InteropServices.MemoryMarshal.AsBytes(Colours.AsSpan()));
        return hash.ToHashCode();
    }
}
