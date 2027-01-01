namespace Utopia.Map;

/// <summary>
/// One of the colony's own tanks or craft. Slot is where its record is in the game's data: it stays
/// the same for as long as the unit lives.
/// </summary>
internal readonly record struct Unit(
    int Slot, int Type, int Column, int Row, int DX, int DY, int Altitude, int Height, int? ToColumn, int? ToRow)
{
    public bool IsTank => Type is 9 or 10;
}

/// <summary>An alien, on the ground or in the air.</summary>
internal readonly record struct Enemy(int Slot, int Type, int Column, int Row, int DX, int DY, int Altitude, int Height);

internal sealed partial class GameMap
{
    private const int AlienCraft = 0x668C, AlienCraftCount = 30;
    private const int Aliens = 0x6998, AlienCount = 60;
    private const int AlienSize = 26;

    // Record: 0 type, 1 column, 2 row, 3-4 offset in the cell, 6-7 speed, 9 what it is doing,
    // 11-12 where it is going, 14-15 fuel, 16 height above ground.
    private const int Craft = 0x6FB0, CraftCount = 40;
    private const int Tanks = 0x7370, TankCount = 99;
    private const int RecordSize = 24;
    private const ushort OrderCraft = 0xE0FF, LandCraft = 0xE09F;     // the game's own order routines

    public List<Unit> OwnUnits()
    {
        var units = new List<Unit>();
        for (int i = 0; i < CraftCount; i++) Add(Craft + i * RecordSize, units);
        for (int i = 0; i < TankCount; i++) Add(Tanks + i * RecordSize, units);
        return units;
    }

    private void Add(int slot, List<Unit> units)
    {
        int at = Data + slot, type = Ram[at];
        bool tank = type is 9 or 10, craft = type is >= 11 and <= 16;
        if (!(tank || craft && slot < Tanks) || Ram[at + 1] >= Columns - 2 || Ram[at + 2] >= Rows - 2) return;
        int column = (sbyte)Ram[at + 11], row = (sbyte)Ram[at + 12];
        bool going = column >= 0 && row >= 0 && Ram[at + 9] + (tank ? 1 : 0) != 0;
        int height = Word(TypeTable + (type - 1) * TypeSize + 10) + 1;
        units.Add(new Unit(slot, type, Ram[at + 1], Ram[at + 2], (sbyte)Ram[at + 3], (sbyte)Ram[at + 4],
            slot < Tanks ? (sbyte)Ram[at + 16] : 0, Math.Min(height, 64), going ? column : null, going ? row : null));
    }

    public List<Enemy> Enemies()
    {
        var enemies = new List<Enemy>();
        for (int i = 0; i < AlienCraftCount; i++) AddEnemy(AlienCraft + i * AlienSize, true, enemies);
        for (int i = 0; i < AlienCount; i++) AddEnemy(Aliens + i * AlienSize, false, enemies);
        return enemies;
    }

    private void AddEnemy(int slot, bool flying, List<Enemy> enemies)
    {
        int at = Data + slot, type = Ram[at];
        if (type == 0 || type > Types || Ram[at + 1] >= Columns - 2 || Ram[at + 2] >= Rows - 2) return;
        int height = Word(TypeTable + (type - 1) * TypeSize + 10) + 1;
        enemies.Add(new Enemy(slot, type, Ram[at + 1], Ram[at + 2], (sbyte)Ram[at + 3], (sbyte)Ram[at + 4],
            flying ? (sbyte)Ram[at + 16] : 0, Math.Min(height, 64)));
    }

    /// <summary>The game shoots by itself at any enemy this many cells away; this is whether a unit can.</summary>
    public bool IsArmed(Unit unit) =>
        Ram[Data + (unit.IsTank ? 0x2D8B : 0x2D8C + Ram[Data + unit.Slot + 13])] != 0;

    /// <summary>
    /// Sends units to a cell (counted inside the border, as the records are). Craft land there unless
    /// hover is set. Returns what could not be done, or null.
    /// </summary>
    public string Move(IEnumerable<Unit> units, int column, int row, bool hover)
    {
        column = Math.Clamp(column, 0, Columns - 3);
        row = Math.Clamp(row, 0, Rows - 3);
        string problem = null;
        foreach (var unit in units)
        {
            int at = Data + unit.Slot;
            if (!unit.IsTank)
            {
                if (Word(at + 14) == 0) { problem = "A craft has no fuel."; continue; }
                if (Ram[at + 9] == 0 && unit.Column == column && unit.Row == row) continue;
            }
            Ram[at + 11] = (byte)column;
            Ram[at + 12] = (byte)row;
            if (unit.IsTank)
                Ram[at + 16] = Ram[at + 17] = Ram[at + 18] = 0xFF;     // just what the game's group order does
            else if (!GameCall.Run(machine, OrderCraft, cpu => { cpu.R[Cpu.SI] = (ushort)unit.Slot; cpu.R[Cpu.BX] = (ushort)(hover ? 3 : 2); }))
                problem = "Craft can only be ordered while the game shows its main screen.";
        }
        return problem;
    }

    /// <summary>Tanks stop where they are; craft land.</summary>
    public string Stop(IEnumerable<Unit> units)
    {
        string problem = null;
        foreach (var unit in units)
        {
            int at = Data + unit.Slot;
            if (unit.IsTank)
            {
                Ram[at + 11] = 0xFF;
                Ram[at + 3] = Ram[at + 4] = Ram[at + 6] = Ram[at + 7] = 0;
            }
            else if (!GameCall.Run(machine, LandCraft, cpu => { cpu.R[Cpu.SI] = (ushort)unit.Slot; cpu.R[Cpu.BX] = 0; }))
                problem = "Craft can only be ordered while the game shows its main screen.";
        }
        return problem;
    }
}
