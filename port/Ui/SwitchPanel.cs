namespace Utopia.Ui;

/// <summary>
/// Four switches for the full map in the style of the game's icons: ore, fuel, radar range and flux pod
/// range. The frame and the blank button are cut from the game's own panel, so they match it.
/// </summary>
internal static class SwitchPanel
{
    public const int Width = 48, Height = 44, Count = 4;

    private const int Tile = 18, Pitch = 19, Frame = 3, RightColumn = 27;
    private const uint Black = 0xFF000000, Yellow = 0xFFE8E800;

    // 14 x 14 drawings for the middle of a button, in the order of the switches.
    private static readonly string[][] Glyphs =
    [
        [   // ORE
            "..............",
            "..............",
            "..............",
            "..............",
            ".##..###..####",
            "#..#.#..#.#...",
            "#..#.#..#.###.",
            "#..#.###..#...",
            "#..#.#.#..#...",
            ".##..#..#.####",
            "..............",
            "..............",
            "..............",
            "..............",
        ],
        [   // FL, as on the radar screen
            "..............", "..............", "..............", "..............",
            ".#####..#.....", ".#......#.....", ".#......#.....", ".####...#.....",
            ".#......#.....", ".#......#####.", "..............", "..............", "..............", "..............",
        ],
        [   // radar range: rings
            "..............", "....######....", "..##......##..", ".#..........#.", ".#...####...#.",
            "#...#....#...#", "#...#.##.#...#", "#...#.##.#...#", "#...#....#...#", ".#...####...#.",
            ".#..........#.", "..##......##..", "....######....", "..............",
        ],
        [   // power: a flash
            ".......####...", "......####....", ".....####.....", "....####......", "...####.......",
            "..#########...", ".....####.....", "....####......", "....###.......", "...###........",
            "...##.........", "..##..........", "..#...........", "..............",
        ],
    ];

    /// <summary>A button's place within the panel.</summary>
    public static Rectangle Button(int i) => new(i % 2 == 0 ? Frame : RightColumn, Frame + i / 2 * Pitch, Tile, Tile);

    /// <summary>
    /// Makes the panel's picture from the game's icon panel (icons: its 48 x 100 pixels) with the
    /// switches that are on lit up.
    /// </summary>
    public static uint[] Compose(uint[] icons, int on)
    {
        var art = new uint[Width * Height];
        // The top two rows of buttons with their frame, then the frame from under the last row.
        Array.Copy(icons, art, Width * (Height - 4));
        Array.Copy(icons, 96 * Width, art, Width * (Height - 4), Width * 4);

        var blank = Blank(icons);
        for (int i = 0; i < Count; i++)
        {
            var at = Button(i);
            bool lit = (on >> i & 1) != 0;
            for (int y = 2; y < Tile - 2; y++)
                for (int x = 2; x < Tile - 2; x++)
                {
                    uint c = blank[y * Tile + x];
                    // A lit button is darker, so that its yellow drawing stands out.
                    if (lit) c = 0xFF000000 | (c & 0xFEFEFE) >> 1;
                    art[(at.Y + y) * Width + at.X + x] = c;
                }
            for (int y = 0; y < 14; y++)
                for (int x = 0; x < 14; x++)
                    if (Glyphs[i][y][x] == '#') art[(at.Y + 2 + y) * Width + at.X + 2 + x] = lit ? Yellow : Black;
        }
        return art;
    }

    // ---- the zoom buttons: the same frame round one row, a minus and a plus ----

    public const int ZoomHeight = Frame + Pitch + 4;

    /// <summary>The magnifications they step through, as window pixels for each pixel of the art.</summary>
    public static readonly float[] Zooms = [0.25f, 0.5f, 1, 2, 3, 4];

    /// <summary>The next magnification out (way -1) or in (way 1) from the present one.</summary>
    public static float NextZoom(float now, int way) => way > 0
        ? Zooms.FirstOrDefault(z => z > now * 1.01f, Zooms[^1])
        : Zooms.LastOrDefault(z => z < now * 0.99f, Zooms[0]);

    /// <summary>The picture of the zoom buttons; one that can go no further is drawn faded (bit 0 minus, bit 1 plus).</summary>
    public static uint[] ComposeZooms(uint[] icons, int spent)
    {
        var art = new uint[Width * ZoomHeight];
        Array.Copy(icons, art, Width * (ZoomHeight - 4));
        Array.Copy(icons, 96 * Width, art, Width * (ZoomHeight - 4), Width * 4);
        var blank = Blank(icons);
        for (int i = 0; i < 2; i++)
        {
            var at = Button(i);
            for (int y = 2; y < Tile - 2; y++)
                for (int x = 2; x < Tile - 2; x++) art[(at.Y + y) * Width + at.X + x] = blank[y * Tile + x];
            uint ink = (spent >> i & 1) != 0 ? 0xFF505068 : Black;
            for (int n = 4; n < 14; n++)
                for (int thick = 8; thick < 10; thick++)
                {
                    art[(at.Y + thick) * Width + at.X + n] = ink;                    // across
                    if (i == 1) art[(at.Y + n) * Width + at.X + thick] = ink;        // and down, for plus
                }
        }
        return art;
    }

    /// <summary>A button with nothing drawn on it: each pixel taken from a button that has none there.</summary>
    private static uint[] Blank(uint[] icons)
    {
        var blank = new uint[Tile * Tile];
        for (int y = 0; y < Tile; y++)
            for (int x = 0; x < Tile; x++)
                for (int i = 0; i < 10; i++)
                {
                    uint c = icons[(Frame + i / 2 * Pitch + y) * Width + (i % 2 == 0 ? Frame : RightColumn) + x];
                    blank[y * Tile + x] = c;
                    if ((c >> 16 & 255) > 75) break;          // not part of a drawing
                }
        return blank;
    }
}
