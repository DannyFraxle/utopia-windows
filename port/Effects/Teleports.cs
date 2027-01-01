using Utopia.Map;

namespace Utopia.Effects;

/// <summary>
/// The Tank Teleport: when the game moves a tank to a marker, the tank breaks up and rises out of the
/// old place and forms again at the new one. Used by both the game's screen and the full map.
/// </summary>
internal sealed class Teleports
{
    private const float Length = 1.6f;
    private const int PatchWidth = 48, PatchHeight = 40;

    private static readonly Color Blue = Color.FromArgb(110, 200, 255);

    // From and To are the bottom middle of the tank's picture, in whole-map pixels.
    private readonly record struct Jump(double Start, PointF From, PointF To, uint[] Tank);

    private readonly GameMap map;
    private readonly List<Jump> jumps = [];
    private readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();

    public Teleports(Machine machine)
    {
        map = new GameMap(machine);
        machine.Teleported = (tank, marker) => Add(machine, tank, marker);
    }

    /// <summary>Holds the effect at one moment, for test pictures.</summary>
    public double? FixedTime { get; set; }

    private double Now => FixedTime ?? clock.Elapsed.TotalSeconds;

    public bool Active
    {
        get
        {
            jumps.RemoveAll(j => Now > j.Start + Length);
            return jumps.Count > 0;
        }
    }

    // Called just before the game moves the tank, so its record still says where it is.
    private void Add(Machine machine, int tank, int marker)
    {
        if (!map.IsLoaded) return;
        int record = 0x1420 + tank, target = 0x1420 + marker;
        var from = Foot(machine.Ram[record + 1], machine.Ram[record + 2]);
        var to = Foot(machine.Ram[target + 1], machine.Ram[target + 2]);
        jumps.Add(new(Now, from, to, Cut(machine, record, from)));
    }

    private static PointF Foot(int column, int row)
    {
        var (x, bottom) = MapRenderer.Position(column + 1, row + 1);
        return new PointF(x + 16, bottom);
    }

    /// <summary>The tank's own pixels: what the map has with it and not without it.</summary>
    private uint[] Cut(Machine machine, int record, PointF foot)
    {
        var with = new uint[MapRenderer.WorldWidth * MapRenderer.WorldHeight];
        var without = new uint[with.Length];
        MapRenderer.DrawAll(map, with);
        byte type = machine.Ram[record];
        machine.Ram[record] = 0;
        MapRenderer.DrawAll(map, without);
        machine.Ram[record] = type;

        var patch = new uint[PatchWidth * PatchHeight];
        for (int y = 0; y < PatchHeight; y++)
            for (int x = 0; x < PatchWidth; x++)
            {
                int wx = (int)foot.X - PatchWidth / 2 + x, wy = (int)foot.Y - PatchHeight + 8 + y;
                if (wx < 0 || wy < 0 || wx >= MapRenderer.WorldWidth || wy >= MapRenderer.WorldHeight) continue;
                int at = wy * MapRenderer.WorldWidth + wx;
                if (with[at] != without[at]) patch[y * PatchWidth + x] = with[at];
            }
        return patch;
    }

    /// <summary>Draws over a picture that shows the map from the given point at the given zoom.</summary>
    public void Render(Shaders s, PointF from, float zoom)
    {
        double now = Now;
        float time = (float)(now % 3600);
        // The columns replace what is under them, so all of them go down before any light is added.
        foreach (var jump in jumps) Both(jump, Column);
        foreach (var jump in jumps) Both(jump, Light);

        void Both(Jump jump, Action<Jump, float, float, float, bool> draw)
        {
            float t = (float)(now - jump.Start) / Length;
            if (t < 0 || t > 1) return;
            foreach (bool leaving in (ReadOnlySpan<bool>)[true, false])
            {
                var place = leaving ? jump.From : jump.To;
                draw(jump, t, (place.X - from.X) * zoom, (place.Y - from.Y) * zoom, leaving);
            }
        }

        void Column(Jump jump, float t, float x, float ground, bool leaving) =>
            s.Transport(x, ground + 2 * zoom, 18 * zoom, 70 * zoom, Blue, t, time);

        void Light(Jump jump, float t, float x, float ground, bool leaving)
        {
            s.Glow(x, ground - 8 * zoom, 34 * zoom, Blue, 0.7f * MathF.Sin(MathF.PI * t));
            s.Glow(x, ground - 8 * zoom, (10 + 30 * t) * zoom, Color.White, MathF.Max(0, 1 - t * 4));
            s.Ring(x, ground - 7 * zoom, 44 * zoom * MathF.Sqrt(t), 7 * zoom, 5 * zoom * (1 - t), Blue, 0.8f * (1 - t));
            // The tank itself: coming apart where it was, coming together where it is going.
            float apart = leaving ? t / 0.7f : 1 - t / 0.7f;
            if (apart is > 0 and < 1 || leaving && apart <= 0)
                s.Dissolve(jump.Tank, PatchWidth, PatchHeight, x - PatchWidth / 2 * zoom,
                    ground - (PatchHeight - 8) * zoom, zoom, apart, Blue);
        }
    }
}
