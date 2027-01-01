namespace Utopia.Map;

/// <summary>
/// What the colony can see and what it has found, by the rules the game's radar screen uses.
/// Cells are numbered row x Columns + column.
/// </summary>
internal sealed partial class GameMap
{
    private const int OreFlag = 0x8000, FuelFlag = 0x0800, OwnFlag = 0x0400;
    private const int SurveyReach = 5;

    private int CellWord(int column, int row) => Word(CellBase + row * RowBytes + column * 2);

    /// <summary>
    /// The cells inside radar range: a disc round each of the colony's buildings, its size by what the
    /// building is. The discs are the game's own (1120:980E, tables at DS:43EA, 441B and 45D4).
    /// </summary>
    public bool[] RadarCover()
    {
        var cover = new bool[Columns * Rows];
        if ((Word(Data + 0x2C85) & 2) != 0) { Array.Fill(cover, true); return cover; }
        bool working = Ram[Data + 0x2CD9] < 4;                     // else the big radars are out

        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
            {
                int word = CellWord(column, row);
                if ((word & OwnFlag) == 0) continue;
                int tile = word & 0x3FF;                           // the game counts tiles from 1 here
                var (table, size) = tile is >= 6 and < 10 ? (0x441B, 21) : tile is >= 10 and < 14 ? (0x45D4, 31) : (0x43EA, 7);
                if (size > 7 && !working) continue;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        int c = column + x - size / 2, r = row + y - size / 2;
                        if (c >= 0 && c < Columns && r >= 0 && r < Rows && Ram[Data + table + y * size + x] != 0) cover[r * Columns + c] = true;
                    }
            }
        return cover;
    }

    /// <summary>
    /// Where a building can go for power: a flux pod (tiles 0-2) must be in the 24 x 24 cells from twelve
    /// before the building's cell to eleven after it (1120:1CE8).
    /// </summary>
    public bool[] PowerCover()
    {
        var cover = new bool[Columns * Rows];
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
            {
                if (Tile(column, row) > 2) continue;
                for (int r = Math.Max(1, row - 11); r <= Math.Min(Rows - 2, row + 12); r++)
                    for (int c = Math.Max(1, column - 11); c <= Math.Min(Columns - 2, column + 12); c++)
                        cover[r * Columns + c] = true;
            }
        return cover;
    }

    /// <summary>
    /// Moves the turning and blinking buildings on a frame, outside the game's view. The game does this
    /// only for the 8 x 8 cells it is showing (1120:2EA5); this runs each time it does, so the rest of
    /// the map keeps step.
    /// </summary>
    public void AnimateOutsideView()
    {
        int left = Word(Data + 0x2CE9) + 1, top = Word(Data + 0x2CEB) + 1;
        bool radarsWork = Ram[Data + 0x2CD9] < 4;
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
            {
                if (column >= left && column < left + 8 && row >= top && row < top + 8) continue;
                int word = CellWord(column, row);
                if ((word & OwnFlag) == 0) continue;
                int frame = word & 0x3FF;
                if (frame is >= 1 and <= 3) frame = frame % 3 + 1;                  // flux pods
                else if (frame is >= 6 and <= 13 && radarsWork)                     // two sets of four
                {
                    frame++;
                    if (frame is 10 or > 13) frame -= 4;
                }
                else continue;
                Ram[CellBase + row * RowBytes + column * 2] = (byte)frame;
            }
    }

    /// <summary>Where the flux pods stand.</summary>
    public List<(int Column, int Row)> FluxPods()
    {
        var pods = new List<(int, int)>();
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
                if (Tile(column, row) <= 2) pods.Add((column, row));
        return pods;
    }

    /// <summary>The ore, or fuel, that has been found: within five cells of a building (1120:9607).</summary>
    public List<(int Column, int Row)> Deposits(bool fuel)
    {
        int flag = fuel ? FuelFlag : OreFlag;
        bool all = (Word(Data + 0x2C83) & (fuel ? 0x400 : 0x200)) != 0;
        var near = new bool[Columns * Rows];
        if (!all)
            for (int row = 1; row < Rows - 1; row++)
                for (int column = 1; column < Columns - 1; column++)
                {
                    if ((CellWord(column, row) & OwnFlag) == 0) continue;
                    for (int r = Math.Max(0, row - SurveyReach); r <= Math.Min(Rows - 1, row + SurveyReach); r++)
                        for (int c = Math.Max(0, column - SurveyReach); c <= Math.Min(Columns - 1, column + SurveyReach); c++)
                            near[r * Columns + c] = true;
                }

        var found = new List<(int, int)>();
        for (int row = 1; row < Rows - 1; row++)
            for (int column = 1; column < Columns - 1; column++)
                if ((CellWord(column, row) & flag) != 0 && (all || near[row * Columns + column])) found.Add((column, row));
        return found;
    }
}
