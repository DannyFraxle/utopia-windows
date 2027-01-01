using System.Drawing.Drawing2D;

namespace Utopia.Map;

/// <summary>
/// Box selection, number-key groups and point-and-click orders on the full map.
///
/// The game's units shoot by themselves at whatever comes within three cells, so an attack order is
/// only a matter of keeping the attackers near their target until it is gone: Update does that.
/// </summary>
internal sealed class Commander(GameMap map)
{
    private readonly HashSet<int> selected = [];
    private readonly Dictionary<int, int[]> groups = [];
    private readonly Dictionary<int, (int Slot, int Type)> attacks = [];     // by attacking unit
    private const int Reach = 2;                  // cells to close to: one inside the range of the guns

    public bool Any => selected.Count > 0;

    /// <summary>A line to show about the selection or the last order.</summary>
    public string Message { get; private set; }

    public IEnumerable<Unit> Selected => map.OwnUnits().Where(u => selected.Contains(u.Slot));

    /// <summary>The picture of a unit in whole-map pixels.</summary>
    public static RectangleF Bounds(Unit unit)
    {
        var (x, bottom) = MapRenderer.Position(unit.Column + 1, unit.Row + 1);
        return new RectangleF(x + unit.DX + 4, bottom + unit.DY - unit.Altitude - unit.Height + 1, 24, unit.Height);
    }

    /// <summary>Selects what is inside a box (or under a click: an empty box). add keeps what was selected.</summary>
    public void Select(RectangleF box, bool add)
    {
        var found = map.OwnUnits().Where(u => box.IsEmpty ? Bounds(u).Contains(box.Location) : box.IntersectsWith(Bounds(u))).ToList();
        if (box.IsEmpty && found.Count > 1) found = [found[^1]];
        if (!add) selected.Clear();
        else if (box.IsEmpty && found.Count == 1 && selected.Remove(found[0].Slot)) found.Clear();
        foreach (var unit in found) selected.Add(unit.Slot);
        Describe();
    }

    public bool IsUnitAt(PointF point) => map.OwnUnits().Any(u => Bounds(u).Contains(point));

    public static RectangleF Bounds(Enemy enemy)
    {
        var (x, bottom) = MapRenderer.Position(enemy.Column + 1, enemy.Row + 1);
        return new RectangleF(x + enemy.DX + 4, bottom + enemy.DY - enemy.Altitude - enemy.Height + 1, 24, enemy.Height);
    }

    public Enemy? EnemyAt(PointF point)
    {
        foreach (var enemy in map.Enemies())
            if (Bounds(enemy).Contains(point)) return enemy;
        return null;
    }

    public void Attack(Enemy enemy)
    {
        var armed = Selected.Where(map.IsArmed).ToList();
        foreach (var unit in armed) attacks[unit.Slot] = (enemy.Slot, enemy.Type);
        Message = armed.Count == 0 ? "None of these has a weapon." : $"{armed.Count} attacking";
        Update();
    }

    /// <summary>Keeps attackers closing on their targets. Call a few times a second.</summary>
    public void Update()
    {
        if (attacks.Count == 0) return;
        if (!map.IsLoaded) { attacks.Clear(); return; }
        var units = map.OwnUnits().ToDictionary(u => u.Slot);
        var enemies = map.Enemies().ToDictionary(e => e.Slot);
        foreach (var (slot, target) in attacks.ToList())
        {
            if (!units.TryGetValue(slot, out var unit)) { attacks.Remove(slot); continue; }
            if (!enemies.TryGetValue(target.Slot, out var enemy) || enemy.Type != target.Type)
            {
                attacks.Remove(slot);
                Halt(unit);
                Message = "Target destroyed.";
                continue;
            }
            int apart = Math.Max(Math.Abs(enemy.Column - unit.Column), Math.Abs(enemy.Row - unit.Row));
            if (apart <= Reach) Halt(unit);
            else if (unit.ToColumn != enemy.Column || unit.ToRow != enemy.Row)
                map.Move([unit], enemy.Column, enemy.Row, hover: true);
        }
    }

    /// <summary>Lets a unit finish the cell it is in and stay there.</summary>
    private void Halt(Unit unit)
    {
        if (unit.ToColumn != null && (unit.ToColumn != unit.Column || unit.ToRow != unit.Row))
            map.Move([unit], unit.Column, unit.Row, hover: true);
    }

    public void Clear() { selected.Clear(); Message = null; }

    private void CallOff() { foreach (int slot in selected) attacks.Remove(slot); }

    private void Describe()
    {
        int tanks = Selected.Count(u => u.IsTank), craft = Selected.Count() - tanks;
        Message = selected.Count == 0 ? null : $"{tanks} tanks, {craft} craft selected";
    }

    public void Move(int column, int row, bool hover)
    {
        CallOff();
        Message = map.Move(Selected.ToList(), column, row, hover) ?? Message;
    }

    public void Stop()
    {
        CallOff();
        Message = map.Stop(Selected.ToList()) ?? Message;
    }

    public void Store(int group)
    {
        groups[group] = [.. selected];
        Message = $"Group {group} set: {selected.Count} units";
    }

    public void Recall(int group)
    {
        if (!groups.TryGetValue(group, out var slots)) return;
        selected.Clear();
        selected.UnionWith(slots);
        selected.IntersectWith(map.OwnUnits().Select(u => u.Slot));
        Describe();
    }

    /// <summary>Marks round the selected units and where they are heading.</summary>
    public void Paint(Graphics g, PointF from, float zoom)
    {
        PointF Window(float x, float y) => new((x - from.X) * zoom, (y - from.Y) * zoom);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var ring = new Pen(Color.Lime, 2);
        using var path = new Pen(Color.FromArgb(150, Color.Lime), 1) { DashStyle = DashStyle.Dash };
        if (attacks.Count > 0)
        {
            using var hostile = new Pen(Color.Red, 2);
            var targets = attacks.Values.Select(a => a.Slot).ToHashSet();
            foreach (var enemy in map.Enemies().Where(e => targets.Contains(e.Slot)))
            {
                var bounds = Bounds(enemy);
                var corner = Window(bounds.X, bounds.Y);
                g.DrawEllipse(hostile, corner.X, corner.Y, Math.Max(bounds.Width * zoom, 6), Math.Max(bounds.Height * zoom, 6));
            }
        }
        foreach (var unit in Selected)
        {
            var bounds = Bounds(unit);
            var corner = Window(bounds.X, bounds.Y);
            g.DrawEllipse(ring, corner.X, corner.Y, Math.Max(bounds.Width * zoom, 6), Math.Max(bounds.Height * zoom, 6));
            if (unit.ToColumn is not int column || unit.ToRow is not int row) continue;
            var (x, bottom) = MapRenderer.Position(column + 1, row + 1);
            var target = Window(x + MapRenderer.HalfWidth, bottom - MapRenderer.HalfHeight);
            g.DrawLine(path, Window(bounds.X + bounds.Width / 2, bounds.Bottom - 4), target);
            g.DrawLine(ring, target.X - 5, target.Y - 5, target.X + 5, target.Y + 5);
            g.DrawLine(ring, target.X - 5, target.Y + 5, target.X + 5, target.Y - 5);
        }
    }
}
