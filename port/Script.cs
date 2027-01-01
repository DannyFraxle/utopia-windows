using System.Drawing.Imaging;

namespace Utopia;

/// <summary>Windowless runs for testing: "run 2; key 2 49; click 100 50; shot name" separated by semicolons.</summary>
internal static class Script
{
    private static GameWindow window;

    private static void Pump(double seconds)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed.TotalSeconds < seconds) { Application.DoEvents(); Thread.Sleep(2); }
    }

    private static void Send(string handler, EventArgs e) =>
        typeof(GameWindow).GetMethod(handler, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, [e]);

    public static int Run(Machine machine, string script, string outputDirectory)
    {
        var frame = new uint[320 * 200];
        Directory.CreateDirectory(outputDirectory);
        void Seconds(double s) => machine.Run((long)(s * machine.Rate));

        foreach (string command in script.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] a = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            switch (a[0])
            {
                case "run": Seconds(double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture)); break;
                case "key":                            // key <scancode> <ascii code>
                    byte scan = byte.Parse(a[1]);
                    char ascii = (char)int.Parse(a[2]);
                    machine.Key(scan, ascii, true); Seconds(0.15);
                    machine.Key(scan, ascii, false); Seconds(0.15);
                    break;
                case "click":                          // click <x> <y> [button], in 320x200 pixels
                    int x = int.Parse(a[1]) * 2, y = int.Parse(a[2]), button = a.Length > 3 ? int.Parse(a[3]) : 1;
                    machine.Mouse(x, y, 0); Seconds(0.2);
                    machine.Mouse(x, y, button); Seconds(0.2);
                    machine.Mouse(x, y, 0); Seconds(0.3);
                    break;
                case "trace":                          // trace <seconds> [segment length]: who writes there (default: the screen)
                    machine.WatchFrom = a.Length > 2 ? Convert.ToInt32(a[2], 16) * 16 : 0xA0000;
                    machine.WatchLength = a.Length > 3 ? int.Parse(a[3]) : 0x10000;
                    machine.Writers = new();
                    Seconds(double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture));
                    foreach (var w in machine.Writers.OrderByDescending(w => w.Value).Take(60))
                        Console.WriteLine($"{w.Key.Item1:X4}:{w.Key.Item2:X4} {w.Value}");
                    machine.Writers = null;
                    break;
                case "dump":                           // dump <name>: all memory, for study
                    File.WriteAllBytes(Path.Combine(outputDirectory, a[1] + ".mem"), machine.Ram);
                    File.WriteAllBytes(Path.Combine(outputDirectory, a[1] + ".pal"), machine.Vga.Dac.SelectMany(BitConverter.GetBytes).ToArray());
                    Console.WriteLine($"cs={machine.Cpu.S[Cpu.CS]:X4} ds={machine.Cpu.S[Cpu.DS]:X4} es={machine.Cpu.S[Cpu.ES]:X4}");
                    break;
                case "checkmap":                       // compare the C# map drawing with the game's
                    // Wait for the moment a frame is finished: the game is about to copy it to the screen.
                    for (int step = 0; step < 2_000_000 && !(machine.Cpu.S[Cpu.CS] == 0x1120 && machine.Cpu.IP == 0x7E56); step++)
                        machine.Run(1);
                    Console.WriteLine(Map.MapCheck.Run(machine));
                    break;
                case "poke":                           // poke <data offset hex> <byte> ...: set game variables
                    for (int i = 2; i < a.Length; i++)
                        machine.Ram[0x1420 + Convert.ToInt32(a[1], 16) + i - 2] = Convert.ToByte(a[i], 16);
                    break;
                case "mapclick":                       // mapclick <x> <y>: click in a 1920 x 1080 view of the whole map
                {
                    using var view = new Map.MapView(machine);
                    view.Open(new Size(1920, 1080));
                    view.ShowAll();
                    view.MoveGameView(new Point(int.Parse(a[1]), int.Parse(a[2])));
                    break;
                }
                case "wholemap":                       // wholemap <name>: picture of the entire map
                {
                    var pixels = new uint[Map.MapRenderer.WorldWidth * Map.MapRenderer.WorldHeight];
                    Map.MapRenderer.DrawAll(new Map.GameMap(machine), pixels);
                    using var picture = new Bitmap(Map.MapRenderer.WorldWidth, Map.MapRenderer.WorldHeight, PixelFormat.Format32bppArgb);
                    Screen_.Fill(picture, pixels);
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    break;
                }
                case "mapview":                        // mapview <name> <width> <height> [zoom steps]: the F9 view
                {
                    var size = new Size(int.Parse(a[2]), int.Parse(a[3]));
                    using var view = new Map.MapView(machine);
                    view.Open(size);
                    view.Refresh();
                    if (a.Length > 4) view.Zoom(new Point(size.Width / 2, size.Height / 2), int.Parse(a[4]));
                    using var picture = new Bitmap(size.Width, size.Height);
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    using (var g = Graphics.FromImage(picture)) view.Paint(g);
                    Console.Write($"mapview {a[1]}: first paint {clock.Elapsed.TotalMilliseconds:F0} ms");
                    clock.Restart();
                    while (view.Unfinished) using (var g = Graphics.FromImage(picture)) view.Paint(g);
                    Console.Write($", all smoothed after {clock.Elapsed.TotalMilliseconds:F0} ms");
                    clock.Restart();
                    using (var g = Graphics.FromImage(picture)) view.Paint(g);
                    Console.WriteLine($", again {clock.Elapsed.TotalMilliseconds:F0} ms");
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    break;
                }
                case "smoothshot":                     // smoothshot <name>: the screen after ScaleFX
                    using (Screen_.Capture(machine, frame))
                    using (var scaled = new Scaling.ScaledPicture(320, 200))
                    {
                        var clock = System.Diagnostics.Stopwatch.StartNew();
                        scaled.Update(frame);
                        Console.WriteLine($"scaled the screen in {clock.Elapsed.TotalMilliseconds:F0} ms");
                        scaled.Bitmap.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    }
                    break;
                case "spawn":                          // spawn <type> <column> <row>: a unit made by the game itself
                {
                    ushort type = ushort.Parse(a[1]), column = ushort.Parse(a[2]), row = ushort.Parse(a[3]);
                    bool made = GameCall.Run(machine, (ushort)(type <= 10 ? 0xE43C : 0xE47F), cpu =>
                    {
                        cpu.R[Cpu.AX] = column;
                        cpu.R[Cpu.BX] = row;
                        cpu.R[Cpu.CX] = type;
                        cpu.R[Cpu.DX] = (ushort)(type <= 10 ? 0 : 4);
                        machine.Ram[0x1420 + 0xFD6A] = (byte)column;
                        machine.Ram[0x1420 + 0xFD6C] = (byte)row;
                    });
                    Console.WriteLine($"spawn {type} at {column},{row}: {(made ? "done" : "failed")}");
                    break;
                }
                case "units":                          // list your units
                    foreach (var u in new Map.GameMap(machine).OwnUnits())
                        Console.WriteLine($"  type {u.Type} slot {u.Slot:X4} at {u.Column},{u.Row} height {u.Altitude} to {u.ToColumn},{u.ToRow} fuel {machine.Ram[0x1420 + u.Slot + 14] + 256 * machine.Ram[0x1420 + u.Slot + 15]} state {machine.Ram[0x1420 + u.Slot + 9]}");
                    break;
                case "move":                           // move <column> <row>: send all your units
                {
                    var units = new Map.GameMap(machine);
                    Console.WriteLine($"move: {units.Move(units.OwnUnits(), int.Parse(a[1]), int.Parse(a[2]), false) ?? "ordered"}");
                    break;
                }
                case "stop":
                    var all = new Map.GameMap(machine);
                    Console.WriteLine($"stop: {all.Stop(all.OwnUnits()) ?? "ordered"}");
                    break;
                case "selectshot":                     // selectshot <name>: the map view with everything selected
                {
                    using var view = new Map.MapView(machine);
                    view.Open(new Size(1280, 720));
                    view.Refresh();
                    view.Select(new Rectangle(0, 0, 1280, 720), false);
                    using var picture = new Bitmap(1280, 720);
                    do { using var g = Graphics.FromImage(picture); view.Paint(g); } while (view.Unfinished);
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    break;
                }
                case "alien":                          // alien <type> <column> <row> <hit points>: an enemy for tests
                {
                    int type = int.Parse(a[1]), column = int.Parse(a[2]), row = int.Parse(a[3]);
                    bool flying = type >= 25;
                    int slot = flying ? 0x668C : 0x6998, count = 0x1420 + (flying ? 0x2B2B : 0x2B29);
                    while (machine.Ram[0x1420 + slot] != 0) slot += 26;
                    var record = new byte[26];
                    (record[0], record[1], record[2], record[8], record[9]) = ((byte)type, (byte)column, (byte)row, byte.Parse(a[4]), 6);
                    record[11] = record[12] = 0xFF;
                    if (flying) record[16] = 0x22;
                    record.CopyTo(machine.Ram, 0x1420 + slot);
                    machine.Ram[count]++;
                    machine.Ram[0x1420 + 0x9BF8 + row * 102 + column] |= (byte)(flying ? 2 : 1);
                    break;
                }
                case "attack":                         // attack <seconds>: all your units go for the first enemy
                {
                    var world = new Map.GameMap(machine);
                    var commander = new Map.Commander(world);
                    commander.Select(new RectangleF(0, 0, 10000, 10000), false);
                    var enemies = world.Enemies();
                    if (enemies.Count == 0) { Console.WriteLine("no enemies"); break; }
                    commander.Attack(enemies[0]);
                    Console.WriteLine(commander.Message);
                    double length = double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
                    for (int tick = 0; tick < length * 4; tick++)
                    {
                        Seconds(0.25);
                        commander.Update();
                        if (tick % 12 == 0)
                            Console.WriteLine($"  t={tick / 4}: enemies " + string.Join(" ", world.Enemies().Select(e => $"[{e.Type} at {e.Column},{e.Row} hp {machine.Ram[0x1420 + e.Slot + 8]}]"))
                                + " units " + string.Join(" ", world.OwnUnits().Select(u => $"[{u.Type} at {u.Column},{u.Row}]")));
                    }
                    Console.WriteLine(commander.Message);
                    break;
                }
                case "attackclick":                    // attackclick <name>: select all, right click the first enemy
                {
                    var size = new Size(1920, 1080);
                    using var view = new Map.MapView(machine);
                    view.Open(size);
                    view.ShowAll();
                    view.Refresh();
                    view.Select(new Rectangle(0, 0, size.Width, size.Height), false);
                    var bounds = Map.Commander.Bounds(new Map.GameMap(machine).Enemies()[0]);
                    float scale = Math.Min((float)size.Width / Map.MapRenderer.WorldWidth, (float)size.Height / Map.MapRenderer.WorldHeight);
                    var point = new Point((int)((bounds.X + bounds.Width / 2 - Map.MapRenderer.WorldWidth / 2f) * scale + size.Width / 2f),
                        (int)((bounds.Y + bounds.Height / 2 - Map.MapRenderer.WorldHeight / 2f) * scale + size.Height / 2f));
                    view.Order(point, false);
                    Console.WriteLine($"click at {point.X},{point.Y}: {view.Units.Message}");
                    view.Zoom(point, 7);
                    using var picture = new Bitmap(size.Width, size.Height);
                    do { using var g = Graphics.FromImage(picture); view.Paint(g); } while (view.Unfinished);
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    break;
                }
                case "fxshot":                         // fxshot <name> <zoom steps>: sample effects over the map
                {
                    var size = new Size(1920, 1080);
                    using var view = new Map.MapView(machine) { FixedTime = 100 };
                    view.Open(size);
                    view.Refresh();
                    view.Zoom(new Point(size.Width / 2, size.Height / 2), int.Parse(a[2]));
                    view.Demonstrate();
                    using var picture = new Bitmap(size.Width, size.Height);
                    do { using var g = Graphics.FromImage(picture); view.Paint(g); } while (view.Unfinished);
                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    for (int n = 0; n < 30; n++) { using var g = Graphics.FromImage(picture); view.Paint(g); }
                    Console.WriteLine($"fxshot {a[1]}: {watch.Elapsed.TotalMilliseconds / 30:F1} ms a frame");
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    break;
                }
                case "fight":                          // fight <seconds>: count the hits the game makes
                {
                    int hits = 0;
                    machine.Shot = (attacker, target, damage) => { if (hits++ < 5) Console.WriteLine($"  hit {attacker:X4} -> {target:X4} for {damage}"); };
                    double length = double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
                    if (a.Length > 2)                   // also take a picture a moment after a hit
                    {
                        using var view = new Map.MapView(machine);
                        int seen = 0;
                        var feed = machine.Shot;
                        machine.Shot = (attacker, target, damage) => { seen++; feed(attacker, target, damage); };
                        var size = new Size(1280, 720);
                        view.FixedTime = 100;
                        view.Open(size);
                        view.Refresh();
                        for (int step = 0; step < length * 100 && seen == 0; step++) Seconds(0.01);
                        view.FixedTime = 100.12;
                        view.Refresh();
                        using var picture = new Bitmap(size.Width, size.Height);
                        do { using var g = Graphics.FromImage(picture); view.Paint(g); } while (view.Unfinished);
                        picture.Save(Path.Combine(outputDirectory, a[2] + ".png"), ImageFormat.Png);
                        Console.WriteLine($"picture after {seen} hits");
                        break;
                    }
                    Seconds(length);
                    Console.WriteLine($"{hits} hits");
                    machine.Shot = null;
                    break;
                }
                case "teleport":                       // teleport <column> <row> <name>: the game's own jump, with pictures
                {
                    int tank = -1;
                    for (int at = 0x7370; tank < 0 && at < 0x7370 + 99 * 24; at += 24)
                        if (machine.Ram[0x1420 + at] != 0) tank = at;
                    var teleports = new Effects.Teleports(machine) { FixedTime = 100 };
                    machine.Ram[0x1420 + 0x2D29 + 1] = byte.Parse(a[1]);
                    machine.Ram[0x1420 + 0x2D29 + 2] = byte.Parse(a[2]);
                    bool done = tank >= 0 && GameCall.Run(machine, 0x15C7, cpu =>
                    {
                        cpu.R[Cpu.DI] = (ushort)tank;
                        machine.Ram[0x1420 + 0xFD76] = 0x29;
                        machine.Ram[0x1420 + 0xFD77] = 0x2D;
                    });
                    Console.WriteLine($"teleport: {(done ? "done" : "failed")}, effect {(teleports.Active ? "started" : "missing")}");
                    Seconds(0.5);
                    teleports.FixedTime = 100.4;
                    using var screenEffects = new Effects.GameScreenEffects(machine);
                    using var screen = Screen_.Capture(machine, new uint[320 * 200]);
                    screenEffects.Render(screen, teleports).Save(Path.Combine(outputDirectory, a[3] + ".png"), ImageFormat.Png);
                    screen.Save(Path.Combine(outputDirectory, a[3] + "-plain.png"), ImageFormat.Png);
                    break;
                }
                case "watch":                          // watch <frames> <seconds apart> <name> <zoom steps>
                {
                    var size = new Size(1280, 720);
                    using var view = new Map.MapView(machine);
                    view.Open(size);
                    view.Refresh();
                    view.Zoom(new Point(size.Width / 2, size.Height / 2), int.Parse(a[4]));
                    using var picture = new Bitmap(size.Width, size.Height);
                    var peek = new Map.GameMap(machine);
                    for (int n = 0; n < int.Parse(a[1]); n++)
                    {
                        Seconds(double.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture));
                        view.Refresh();
                        do { using var g = Graphics.FromImage(picture); view.Paint(g); } while (view.Unfinished);
                        picture.Save(Path.Combine(outputDirectory, $"{a[3]}{n}.png"), ImageFormat.Png);
                        var lists = new[] { (0x668C, 30, 26), (0x6998, 60, 26), (0x6FB0, 40, 24), (0x7370, 99, 24), (0x659B, 30, 8), (0x2CB9, 1, 8), (0x2CAD, 1, 8) };
                        Console.WriteLine($"frame {n}: " + string.Join("  ", lists.Select(l => $"{l.Item1:X4}:" + string.Join(",", Enumerable.Range(0, l.Item2)
                            .Select(i => 0x1420 + l.Item1 + i * l.Item3).Where(at => machine.Ram[at] != 0)
                            .Take(4).Select(at => $"t{machine.Ram[at]:X2}@{machine.Ram[at + 1]},{machine.Ram[at + 2]}+{(sbyte)machine.Ram[at + 3]},{(sbyte)machine.Ram[at + 4]}")))));
                    }
                    break;
                }
                case "uiopen":                         // uiopen: the real game window, driven by the ui commands
                    window = new GameWindow(machine, (Sound.SoundService)machine.Sound) { ClientSize = new Size(1600, 900) };
                    window.Show();
                    Pump(1);
                    break;
                case "sequence":                       // tunes follow on, as F6 in the window
                    ((Sound.SoundService)machine.Sound).Sequence = true;
                    break;
                case "uipointer":                      // uipointer <x> <y>: where edge scrolling thinks the mouse is
                    window.TestPointer = new Point(int.Parse(a[1]), int.Parse(a[2]));
                    Pump(double.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture));
                    window.TestPointer = new Point(800, 450);
                    break;
                case "uiwheel":                        // uiwheel <x> <y> <notches>
                    for (int n = 0; n < Math.Abs(int.Parse(a[3])); n++)
                        Send("OnMouseWheel", new MouseEventArgs(MouseButtons.None, 0, int.Parse(a[1]), int.Parse(a[2]), Math.Sign(int.Parse(a[3])) * 120));
                    Pump(1);
                    break;
                case "uihover":                        // uihover <x> <y>: move there, with no time for the real mouse to interfere
                    Send("OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, int.Parse(a[1]), int.Parse(a[2]), 0));
                    break;
                case "tron":                           // tron <hex segment> <bytes>: record who writes there, until troff
                    machine.WatchFrom = Convert.ToInt32(a[1], 16) * 16;
                    machine.WatchLength = int.Parse(a[2]);
                    machine.Writers = new();
                    break;
                case "troff":
                    foreach (var w in machine.Writers.OrderByDescending(w => w.Value).Take(20))
                        Console.WriteLine($"{w.Key.Item1:X4}:{w.Key.Item2:X4} {w.Value}");
                    machine.Writers = null;
                    break;
                case "windows":                        // windows: the boxes the game has drawn
                    Console.WriteLine(string.Join("  ", machine.Windows.Select(w => $"{w.Box.X},{w.Box.Y} {w.Box.Width}x{w.Box.Height}@{w.At / 1_000_000}")));
                    machine.Windows.Clear();
                    break;
                case "lamptiles":                      // which building tiles on the map carry lamps
                {
                    var m = new Map.GameMap(machine);
                    var (lamps, _) = m.Emitters();
                    var found = lamps.Select(l => { var (c, r) = Map.MapRenderer.CellAt(l.At.X - 0, l.At.Y); return (c, r, l.Level); }).ToList();
                    for (int r = 1; r < Map.GameMap.Rows - 1; r++)
                        for (int c = 1; c < Map.GameMap.Columns - 1; c++)
                        {
                            var (left, _) = Map.MapRenderer.Position(c, r);
                            int n = lamps.Count(l => l.Level == c + r && l.At.X > left && l.At.X < left + 32);
                            if (n > 0) Console.WriteLine($"cell {c},{r} tile {m.Tile(c, r)} flat {m.IsFlat(m.Tile(c, r))} lamps {n}");
                        }
                    break;
                }
                case "base":                           // base: the game's view, and where the buildings are
                {
                    var m = new Map.GameMap(machine);
                    var cells = m.BuildingCells().Select(i => (C: i % Map.GameMap.Columns, R: i / Map.GameMap.Columns)).ToList();
                    Console.WriteLine($"view {m.View}; {cells.Count} cells" + (cells.Count == 0 ? "" :
                        $", columns {cells.Min(c => c.C)}-{cells.Max(c => c.C)}, rows {cells.Min(c => c.R)}-{cells.Max(c => c.R)}: "
                        + string.Join(" ", cells.Take(40).Select(c => $"{c.C},{c.R}:{m.Tile(c.C, c.R)}"))));
                    break;
                }
                case "ownpointer":                     // before the game starts, as the window has it
                    machine.OwnPointer = true;
                    break;
                case "uikey":                          // uikey <key name>
                    Send("OnKeyDown", new KeyEventArgs(Enum.Parse<Keys>(a[1])));
                    Pump(0.5);
                    break;
                case "uihold":                         // uihold <x> <y> <seconds>: press and keep pressed
                {
                    var at = new Point(int.Parse(a[1]), int.Parse(a[2]));
                    Send("OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));
                    Pump(double.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture));
                    Send("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));
                    Pump(0.5);
                    break;
                }
                case "uitap":                          // press and release with nothing between
                {
                    var at = new Point(int.Parse(a[1]), int.Parse(a[2]));
                    Send("OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, 0));
                    Pump(0.3);
                    Send("OnMouseDown", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));
                    Send("OnMouseUp", new MouseEventArgs(MouseButtons.Left, 1, at.X, at.Y, 0));
                    Pump(2);
                    break;
                }
                case "animcheck":
                {
                    string Frames() => string.Join(" ", Enumerable.Range(0, 102 * 77).Select(i => (Cell: i, Word: machine.Ram[0x1420 + 0xB9DA + i * 2] | machine.Ram[0x1420 + 0xB9DB + i * 2] << 8))
                        .Where(c => (c.Word & 0x400) != 0 && (c.Word & 0x3FF) is >= 1 and <= 13).Select(c => $"{c.Cell % 102},{c.Cell / 102}:{c.Word & 0x3FF}"));
                    Console.WriteLine($"view {machine.Ram[0x1420 + 0x2CE9]},{machine.Ram[0x1420 + 0x2CEB]}");
                    for (int k = 0; k < 4; k++) { Console.WriteLine("frames " + Frames()); Pump(0.37); }
                    break;
                }
                case "uiwait":
                    Pump(double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                case "uiclick":                        // uiclick <x> <y> [right]: in window pixels
                {
                    var pressed = a.Length > 3 ? MouseButtons.Right : MouseButtons.Left;
                    var at = new Point(int.Parse(a[1]), int.Parse(a[2]));
                    Send("OnMouseMove", new MouseEventArgs(MouseButtons.None, 0, at.X, at.Y, 0));
                    Pump(0.3);
                    Send("OnMouseDown", new MouseEventArgs(pressed, 1, at.X, at.Y, 0));
                    Pump(0.25);
                    Send("OnMouseUp", new MouseEventArgs(pressed, 1, at.X, at.Y, 0));
                    Pump(1);
                    break;
                }
                case "uishot":
                {
                    using var picture = new Bitmap(window.Width, window.Height);
                    window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                    picture.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    Console.WriteLine($"{a[1]}: client {window.ClientSize}, pointer version {machine.PointerVersion}, view {new Map.GameMap(machine).View}, game pointer {machine.Ram[0x1420 + 0x6590] | machine.Ram[0x1420 + 0x6591] << 8},{machine.Ram[0x1420 + 0x6592]}");
                    if (machine.PointerVersion > 0)
                    {
                        using var cursor = new Bitmap(80, 80);
                        using var g = Graphics.FromImage(cursor);
                        g.Clear(Color.Gray);
                        window.Cursor.Draw(g, new Rectangle(0, 0, window.Cursor.Size.Width, window.Cursor.Size.Height));
                        cursor.Save(Path.Combine(outputDirectory, a[1] + "-cursor.png"), ImageFormat.Png);
                    }
                    break;
                }
                case "shot":
                    using (var bitmap = Screen_.Capture(machine, frame))
                        bitmap.Save(Path.Combine(outputDirectory, a[1] + ".png"), ImageFormat.Png);
                    Console.WriteLine($"shot {a[1]}: mode {machine.Vga.Mode:X2} at {machine.Cpu.S[Cpu.CS]:X4}:{machine.Cpu.IP:X4}");
                    break;
            }
            if (machine.Exited) { Console.WriteLine("program exited"); break; }
        }
        return 0;
    }
}
