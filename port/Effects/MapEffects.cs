using Utopia.Map;

namespace Utopia.Effects;

/// <summary>
/// Decides what effects the map has at any moment: shots and explosions from the fighting, the
/// transporter when a new unit appears, dust and smoke where a building goes up, engines, lights, crystals and water. Places are in
/// whole-map pixels and times in seconds.
/// </summary>
internal sealed class MapEffects(GameMap map)
{
    private enum Kind { Bolt, Impact, Explosion, Transport, Build }

    private readonly record struct Effect(Kind Kind, double Start, float Length, PointF At, PointF To, Color Colour, float Size);

    private static readonly Color TankShot = Color.FromArgb(255, 170, 40), CraftShot = Color.FromArgb(60, 220, 255),
        AlienShot = Color.FromArgb(150, 255, 60), Fire = Color.FromArgb(255, 130, 30), Beam = Color.FromArgb(110, 200, 255),
        Dust = Color.FromArgb(205, 195, 180), Soot = Color.FromArgb(105, 98, 95),
        Lamp = Color.FromArgb(255, 200, 70), Gem = Color.FromArgb(255, 150, 255), Engine = Color.FromArgb(80, 140, 255);

    private readonly List<Effect> effects = [];
    private readonly Random random = new(1);

    private List<(PointF At, int Level)> lamps = [], gems = [];
    private int cellsHash;
    private HashSet<int> units, buildings;

    // ---- events from the game ----

    /// <summary>A unit has fired and hit. Called while the game is in the middle of it.</summary>
    public void Shot(int attacker, int target, int damage, double now)
    {
        effects.RemoveAll(e => now > e.Start + e.Length);      // none are drawn while the map is closed
        var from = map.Middle(attacker);
        var to = map.Middle(target);
        var colour = map.IsAlien(attacker) ? AlienShot : map.IsTankSlot(attacker) ? TankShot : CraftShot;
        const float Flight = 0.22f;
        effects.Add(new(Kind.Bolt, now, Flight, from, to, colour, 1));
        if (map.HitPoints(target) <= damage)
            effects.Add(new(Kind.Explosion, now + Flight, 1.4f, to, default, Fire, 1));
        else
            effects.Add(new(Kind.Impact, now + Flight, 0.35f, to, default, colour, 1));
    }

    /// <summary>Looks for things that have appeared since the last look. Call when the map has changed.</summary>
    public void Watch(double now)
    {
        var nowUnits = map.OwnUnits().Select(u => u.Slot).ToHashSet();
        var nowBuildings = map.BuildingCells().ToHashSet();

        // A first look, or a new level, is not something appearing.
        if (units != null && nowBuildings.Except(buildings).Count() < 12)
        {
            foreach (int slot in nowUnits.Except(units))
                effects.Add(new(Kind.Transport, now, 1.6f, map.Middle(slot), default, Beam, 1));
            foreach (int cell in nowBuildings.Except(buildings))
            {
                var (x, bottom) = MapRenderer.Position(cell % GameMap.Columns, cell / GameMap.Columns);
                effects.Add(new(Kind.Build, now, 2.2f, new PointF(x + 16, bottom - 8), default, Dust, 1));
            }
        }
        units = nowUnits;
        buildings = nowBuildings;

        int hash = map.CellsHash();
        if (hash != cellsHash)
        {
            cellsHash = hash;
            (lamps, gems) = map.Emitters();
            if (gems.Count > 600) gems.Clear();          // a pink planet, not crystals
        }
    }

    /// <summary>Puts an explosion, shot or transporter on the map by hand, for tests.</summary>
    public void Demonstrate(PointF at, double now)
    {
        effects.Add(new(Kind.Bolt, now - 0.1, 0.22f, new PointF(at.X - 90, at.Y - 20), new PointF(at.X - 30, at.Y + 20), TankShot, 1));
        effects.Add(new(Kind.Bolt, now - 0.15, 0.22f, new PointF(at.X - 60, at.Y - 50), new PointF(at.X + 20, at.Y - 10), CraftShot, 1));
        effects.Add(new(Kind.Explosion, now - 0.3, 1.4f, at, default, Fire, 1));
        effects.Add(new(Kind.Transport, now - 0.7, 1.6f, new PointF(at.X + 70, at.Y + 10), default, Beam, 1.4f));
        effects.Add(new(Kind.Build, now - 0.6, 2.2f, new PointF(at.X - 70, at.Y + 20), default, Dust, 1));
    }

    /// <summary>Forget what was there before: what appeared while the map was closed is not news.</summary>
    public void Forget()
    {
        units = null;
        effects.Clear();
    }

    // ---- drawing ----

    public void Render(Shaders s, PointF from, float zoom, double now)
    {
        float time = (float)(now % 3600);
        PointF Window(PointF p) => new((p.X - from.X) * zoom, (p.Y - from.Y) * zoom);
        static float Phase(PointF p) => p.X * 0.37f + p.Y * 0.73f;

        // Scenery. Too small to see, and too much work, when zoomed right out.
        if (zoom >= 1)
        {
            // A light behind something stays behind it.
            foreach (var (lamp, level) in lamps)
            {
                var at = Window(lamp);
                if (!s.Sees(at.X, at.Y, 2.6f * zoom) || s.Hidden(at.X, at.Y, level)) continue;
                s.Glow(at.X, at.Y, 2.6f * zoom, Lamp, 0.22f + 0.12f * MathF.Sin(time * 2.3f + Phase(lamp)), level);
            }
            foreach (var (gem, level) in gems)
            {
                float twinkle = MathF.Max(0, MathF.Sin(time * 1.9f + Phase(gem) * 5));
                twinkle = MathF.Pow(twinkle, 24);
                if (twinkle < 0.05f) continue;
                var at = Window(gem);
                if (s.Hidden(at.X, at.Y, level)) continue;
                s.Glow(at.X, at.Y, 4 * zoom, Gem, twinkle, level);
                s.Glow(at.X, at.Y, 1.2f * zoom, Color.White, twinkle, level);
            }
        }

        foreach (var unit in map.OwnUnits())
        {
            if (unit.Altitude <= 4) continue;
            var (x, bottom) = MapRenderer.Position(unit.Column + 1, unit.Row + 1);
            var at = Window(new PointF(x + unit.DX + 16, bottom + unit.DY - unit.Altitude - 2));
            float flicker = 0.55f + 0.15f * MathF.Sin(time * 40 + unit.Slot);
            s.Glow(at.X, at.Y, 7 * zoom, Engine, flicker);
        }

        effects.RemoveAll(e => now > e.Start + e.Length);
        foreach (var e in effects)
        {
            float t = (float)(now - e.Start) / e.Length;
            if (t < 0) continue;
            var at = Window(e.At);
            float unit = zoom * e.Size;
            switch (e.Kind)
            {
                case Kind.Bolt:
                {
                    var to = Window(e.To);
                    PointF Along(float k) => new(at.X + (to.X - at.X) * k, at.Y + (to.Y - at.Y) * k);
                    s.Beam(Along(MathF.Max(0, t - 0.45f)), Along(t), 3.5f * zoom, e.Colour, 1);
                    if (t < 0.4f) s.Glow(at.X, at.Y, 11 * zoom, e.Colour, 1 - t / 0.4f);      // muzzle flash
                    break;
                }
                case Kind.Impact:
                    s.Glow(at.X, at.Y, (6 + 10 * t) * unit, e.Colour, 1 - t);
                    Sparks(s, at, unit, t, 7, e);
                    break;
                case Kind.Explosion:
                    if (t > 0.25f) s.Smoke(at.X, at.Y - 14 * t * unit, (8 + 20 * t) * unit, 0.55f * (1 - t));
                    s.Ring(at.X, at.Y, 70 * unit * MathF.Sqrt(t), 12 * unit, 7 * unit * (1 - t), Fire, 0.5f * (1 - t));
                    s.Glow(at.X, at.Y, 60 * unit * (0.4f + t), Fire, MathF.Max(0, 0.7f - t));              // light on the ground
                    s.Glow(at.X, at.Y - 5 * unit, (9 + 16 * t) * unit, Fire, MathF.Max(0, 1.2f - 1.6f * t));
                    s.Glow(at.X, at.Y - 5 * unit, (5 + 8 * t) * unit, Color.White, MathF.Max(0, 1 - 3.5f * t));
                    Sparks(s, at, unit * 2.2f, t, 22, e);
                    break;
                case Kind.Build:
                    Construction(s, at, unit, t, e);
                    break;
                case Kind.Transport:
                    s.Transport(at.X, at.Y + 10 * unit, 15 * unit, 52 * unit, e.Colour, t, time);
                    s.Glow(at.X, at.Y + 6 * unit, 26 * unit, e.Colour, 0.6f * MathF.Sin(MathF.PI * t));
                    break;
            }
        }
    }

    /// <summary>
    /// A building going up: puffs of dust and smoke round its footing, one after another, each swelling,
    /// drifting upwards and thinning away.
    /// </summary>
    private static void Construction(Shaders s, PointF at, float unit, float t, Effect e)
    {
        const int Puffs = 18;
        var random = new Random((int)(e.Start * 1000) ^ (int)e.At.X * 31 ^ (int)e.At.Y);
        for (int i = 0; i < Puffs; i++)
        {
            float across = random.NextSingle() * 2 - 1, depth = random.NextSingle() * 2 - 1;
            float begins = i * 0.5f / Puffs, age = (t - begins) / 0.5f;
            if (age is < 0 or >= 1) continue;
            float x = at.X + across * 13 * unit + across * 5 * age * unit;
            float y = at.Y + depth * 6 * unit - (3 + 16 * age) * age * unit;
            s.Puff(x, y, (3.5f + 6 * age) * unit, i % 3 == 0 ? Soot : Dust, 0.85f * MathF.Min(1, age * 6) * (1 - age));
        }
    }

    /// <summary>Fragments thrown out that fall back. Each effect always throws them the same way.</summary>
    private static void Sparks(Shaders s, PointF at, float unit, float t, int count, Effect e)
    {
        var random = new Random((int)(e.Start * 1000) ^ count);
        for (int i = 0; i < count; i++)
        {
            float angle = random.NextSingle() * MathF.Tau, speed = 8 + random.NextSingle() * 22, rise = 6 + random.NextSingle() * 26;
            PointF Where(float k) => new(at.X + MathF.Cos(angle) * speed * k * unit,
                at.Y + (MathF.Sin(angle) * speed * k / 2 - rise * k + 30 * k * k) * unit);
            s.Beam(Where(MathF.Max(0, t - 0.08f)), Where(t), 1.3f * unit, e.Colour, 1 - t);
        }
    }
}
