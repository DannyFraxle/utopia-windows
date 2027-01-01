namespace Utopia.Map;

/// <summary>
/// Everything that moves: vehicles, aircraft, aliens and explosions, read from the game's own lists.
///
/// Every record starts with: type, column, row, x offset, y offset, direction (or frame). The game only
/// draws the ones inside its 8 x 8 view; here they can all be drawn.
/// </summary>
/// <remarks>Leaving is 1-5 for a ground unit part way into the next cell, whose ground must go under it.</remarks>
internal readonly record struct Mover(int Column, int Row, int DX, int DY, int PictureStart, int Height, int Leaving);

internal sealed partial class GameMap
{
    private const int TypeTable = Data + 0x1681, TypeSize = 34, Types = 27;
    private const int LowSprites = 0x391F * 16, HighSprites = 0x42BE * 16;    // types 1-21, then 22 up

    /// <summary>A list in the game's data. Altitude is the record byte that lifts the picture, if any.</summary>
    private readonly record struct Table(int Start, int Count, int Size, int Altitude = -1, int Lift = 0, bool OnGround = false);

    private static readonly Table[] Tables =
    [
        new(0x668C, 30, 26, Altitude: 16),
        new(0x6998, 60, 26, OnGround: true),
        new(0x6FB0, 40, 24, Altitude: 16),
        new(0x7370, 99, 24, OnGround: true),
        new(0x659B, 30, 8, Altitude: 6),          // explosions
        new(0x2CB9, 1, 10, Lift: 13),
        new(0x2CAD, 1, 10, Altitude: 6),
    ];

    private static readonly Table Squadrons = new(0x2D29, 8, 10);

    /// <summary>Movers that are drawn in among the tiles, then the squadrons, which go on top of everything.</summary>
    public (List<Mover> InMap, List<Mover> OnTop) Movers()
    {
        var inMap = new List<Mover>();
        var onTop = new List<Mover>();
        foreach (var table in Tables) Read(table, inMap);
        Read(Squadrons, onTop);
        return (inMap, onTop);
    }

    private void Read(Table table, List<Mover> into)
    {
        for (int i = 0; i < table.Count; i++)
        {
            int at = Data + table.Start + i * table.Size;
            int type = Ram[at], column = Ram[at + 1], row = Ram[at + 2];
            if (type == 0 || type > Types || column >= Columns - 2 || row >= Rows - 2) continue;

            int entry = TypeTable + (type - 1) * TypeSize;
            int offset = Word(entry + 14 + Ram[at + 5] * 2);
            if (type == 24) offset += Ram[at + 20] * (Word(entry + 8) << 3);
            int start = (type < 22 ? LowSprites : HighSprites) + ((Word(entry) + offset) & 0xFFFF);
            int height = Word(entry + 10) + 1;
            if (height > 64 || start + height * 16 > Ram.Length) continue;

            int direction = Ram[at + 5];
            bool offset3 = Ram[at + 3] != 0 || Ram[at + 4] != 0;
            int leaving = table.OnGround && offset3 && direction is > 0 and < 6 ? direction : 0;
            int altitude = table.Altitude >= 0 ? (sbyte)Ram[at + table.Altitude] : table.Lift;
            into.Add(new Mover(column, row, (sbyte)Ram[at + 3], (sbyte)Ram[at + 4] - altitude, start, height, leaving));
        }
    }

    public ReadOnlySpan<byte> Picture(Mover mover) => Ram.AsSpan(mover.PictureStart, mover.Height * 16);

    private void HashMovers(ref HashCode hash)
    {
        foreach (var table in Tables) hash.AddBytes(Ram.AsSpan(Data + table.Start, table.Count * table.Size));
        hash.AddBytes(Ram.AsSpan(Data + Squadrons.Start, Squadrons.Count * Squadrons.Size));
    }
}
