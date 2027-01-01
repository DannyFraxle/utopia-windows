namespace Utopia.Map;

/// <summary>
/// Redraws the game's own 8x8 view with the C# renderer and compares it with the picture the original
/// code made. The original starts each frame from a fixed backdrop and draws the tiles over it.
/// </summary>
internal static class MapCheck
{
    private const int Backdrop = 0x7480 * 16, BackBuffer = 0x5994 * 16;
    private const int Width = 256, Height = 159;

    public static string Run(Machine machine)
    {
        var map = new GameMap(machine);
        if (!map.IsLoaded) return "no level loaded";

        var expected = new uint[Width * Height];
        for (int i = 0; i < expected.Length; i++) expected[i] = map.Colours[machine.Ram[Backdrop + i]];

        var (column, row) = map.View;
        MapRenderer.Draw(map, expected, Width, Height, column, row, 8, 8, 112, 38);

        int different = 0, left = Width, top = Height, right = 0, bottom = 0;
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                if (map.Colours[machine.Ram[BackBuffer + y * 320 + x]] == expected[y * Width + x]) continue;
                different++;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        string where = different == 0 ? "" : $", all inside x {left}-{right}, y {top}-{bottom}";
        return $"view at column {column}, row {row}: {different} of {Width * Height} pixels differ{where}";
    }
}
