namespace Utopia;

/// <summary>Memory, ports, interrupt sources and the BIOS services.</summary>
public sealed class Machine
{
    public const double InstructionsPerSecond = 4_000_000;      // the PC the game was paced for

    /// <summary>
    /// How much faster than that the processor runs. The game's main loop (movement, scrolling) goes as
    /// fast as the processor, while the calendar and the music keep to the timer. Run faster,
    /// buildings animate on every other pass.
    /// </summary>
    public double Speed { get; set; } = 1;
    // The main loop waits for the screen, so it goes a whole fraction of the screen's rate. As played it was
    // about 15 a second: with a 60 Hz screen these speeds make it every fourth refresh, or every second.
    public const double OriginalSpeed = 0.875, FastSpeed = 2;              // 15 and 30 a second
    public double Rate => InstructionsPerSecond * Speed;
    private double Refreshes => Speed == 1 ? 70 : 60;          // 70 for the intro, as the VGA had it
    private long loops;
    private bool animated;
    public const ushort BiosSegment = 0xF000, SoundCall = 0xF0, SoundTimer = 0xF1;

    public Sound.SoundService Sound;
    public readonly List<byte> MidiLog = new();      // bytes sent to the emulated MPU-401 (used for verification)
    private readonly Queue<byte> mpuReplies = new();

    public readonly byte[] Ram = new byte[0x100000];
    public readonly Cpu Cpu;
    public readonly Vga Vga = new();
    public readonly Dos Dos;
    public long Count;
    public Dictionary<(ushort, ushort), int> Writers;         // set to record which code writes a range
    public int WatchFrom = 0xA0000, WatchLength = 0x10000;
    public bool Exited;
    // The game's mouse pointer: when OwnPointer is set the window shows it, and the game does not draw it.
    public bool OwnPointer;
    public readonly byte[] Pointer = new byte[100];
    public int PointerVersion;
    private NumberEntry numbers;
    private Map.GameMap animator;

    /// <summary>How many times the buildings have been animated.</summary>
    public int AnimationSteps { get; private set; }
    internal NumberEntry Numbers => numbers ??= new NumberEntry(this);
    // The grey window boxes the game has drawn lately, on its 320 x 200 screen, and when.
    public readonly List<(Rectangle Box, long At)> Windows = new();
    public Action<int, int> Teleported;      // told when a tank is about to teleport: tank record, marker record
    public Action<int, int, int> Shot;       // told when a unit or alien hits: attacker, target, damage

    private readonly Queue<byte> scancodes = new();
    private readonly Queue<ushort> keys = new();
    private byte lastScancode;
    private int pitDivisor = 65536, pitLatch = -1, pitWriteLow = -1;
    private double nextTimer = InstructionsPerSecond / 18.2;
    private bool timerPending;
    private readonly HashSet<string> logged = new();

    // Mouse state, in the driver's 640x200 coordinates.
    private int mouseX = 320, mouseY = 100, mouseButtons, minX, maxX = 639, minY, maxY = 199, motionX, motionY;
    private int mouseMask, mouseEvents;
    private ushort mouseSegment, mouseOffset;
    private readonly int[] presses = new int[3], releases = new int[3];

    public Machine(string gameDirectory, string saveDirectory)
    {
        Cpu = new Cpu(this);
        Dos = new Dos(this, gameDirectory, saveDirectory);
        for (int i = 0; i < 256; i++)
        {
            Write16(0, (ushort)(i * 4), (ushort)i);
            Write16(0, (ushort)(i * 4 + 2), BiosSegment);
        }
        Write16(0x40, 0x10, 0x0021);          // equipment word: colour display
        Write16(0x40, 0x13, 640);             // KiB of conventional memory
        Write16(0x40, 0x63, 0x3D4);
        Ram[0xFFFFE] = 0xFC;                  // model byte: AT
        Vga.SetMode(3);
        ClearText();
    }

    public void Log(string message)
    {
        if (logged.Count < 200 && logged.Add(message)) Console.Error.WriteLine(message);
    }

    // ---- memory ----
    public byte Read8(ushort seg, ushort off)
    {
        int a = ((seg << 4) + off) & 0xFFFFF;
        return a >= 0xA0000 && a < 0xB0000 ? Vga.Read(a - 0xA0000) : Ram[a];
    }

    public void Write8(ushort seg, ushort off, byte v)
    {
        int a = ((seg << 4) + off) & 0xFFFFF;
        if (Writers != null && (uint)(a - WatchFrom) < (uint)WatchLength)
        {
            var at = (Cpu.S[Cpu.CS], Cpu.IP);
            Writers[at] = Writers.GetValueOrDefault(at) + 1;
        }
        if (a >= 0xA0000 && a < 0xB0000) Vga.Write(a - 0xA0000, v);
        else if (a < 0xF0000) Ram[a] = v;
    }

    public ushort Read16(ushort seg, ushort off) => (ushort)(Read8(seg, off) | Read8(seg, (ushort)(off + 1)) << 8);
    public void Write16(ushort seg, ushort off, ushort v)
    {
        Write8(seg, off, (byte)v);
        Write8(seg, (ushort)(off + 1), (byte)(v >> 8));
    }

    // ---- ports ----
    public byte In(int port)
    {
        switch (port)
        {
            case 0x330: return mpuReplies.Count > 0 ? mpuReplies.Dequeue() : (byte)0xFE;
            case 0x331: return (byte)(mpuReplies.Count > 0 ? 0x00 : 0x80);
            case 0x60: return lastScancode;
            case 0x61: return (byte)((Count / 60 & 1) << 4);
            case 0x64: return 0;
            case 0x40:
                {
                    // counter 0, read low byte then high byte
                    if (pitLatch < 0) pitLatch = Counter() | 0x10000;
                    byte b = (pitLatch & 0x10000) != 0 ? (byte)pitLatch : (byte)(pitLatch >> 8);
                    pitLatch = (pitLatch & 0x10000) != 0 ? pitLatch & 0xFFFF : -1;
                    return b;
                }
            case 0x3DA:
                {
                    Vga.ResetAttributeFlipFlop();
                    double frame = Count % (Rate / Refreshes) / (Rate / Refreshes);
                    return (byte)((frame > 0.92 ? 0x09 : 0) | (Count % 128 < 24 ? 1 : 0));
                }
            default:
                if (port >= 0x3C0 && port <= 0x3DF) return Vga.In(port);
                return 0xFF;
        }
    }

    private int Counter()
    {
        double perTick = Rate / 1193182.0;
        return (int)(pitDivisor - 1 - (long)(Count / perTick) % pitDivisor) & 0xFFFF;
    }

    public void Out(int port, byte v)
    {
        switch (port)
        {
            case 0x330: MidiLog.Add(v); break;
            case 0x331: mpuReplies.Enqueue(0xFE); break;     // acknowledge every command
            case 0x43: if ((v & 0xC0) == 0) { pitWriteLow = -1; if ((v & 0x30) == 0) pitLatch = Counter() | 0x10000; } break;
            case 0x40:
                if (pitWriteLow < 0) pitWriteLow = v;
                else
                {
                    pitDivisor = (v << 8 | pitWriteLow) is var d && d != 0 ? d : 65536;
                    pitWriteLow = -1;
                }
                break;
            default:
                if (port >= 0x3C0 && port <= 0x3DF) Vga.Out(port, v);
                break;
        }
    }

    // ---- input ----
    public void Key(byte scancode, char ascii, bool down)
    {
        scancodes.Enqueue((byte)(down ? scancode : scancode | 0x80));
        pendingAscii[scancode & 0x7F] = ascii;
    }
    private readonly char[] pendingAscii = new char[128];

    public void Mouse(int x, int y, int buttons)
    {
        x = Math.Clamp(x, minX, maxX);
        y = Math.Clamp(y, minY, maxY);
        int changed = buttons ^ mouseButtons;
        if (x != mouseX || y != mouseY) mouseEvents |= 1;
        for (int b = 0; b < 3; b++)
        {
            if ((changed >> b & 1) == 0) continue;
            bool down = (buttons >> b & 1) != 0;
            mouseEvents |= (down ? 2 : 8) >> 0 << (b * 2);
            if (down) presses[b]++; else releases[b]++;
        }
        motionX += x - mouseX;
        motionY += y - mouseY;
        mouseX = x; mouseY = y; mouseButtons = buttons;
    }

    // ---- execution ----
    public void Run(long instructions)
    {
        long end = Count + instructions;
        while (Count < end && !Exited)
        {
            if (Count >= nextTimer)
            {
                timerPending = true;
                nextTimer += Rate * pitDivisor / 1193182.0;
            }
            if (Cpu.IF && !Cpu.InterruptShadow && (timerPending || scancodes.Count > 0 || (mouseMask & mouseEvents) != 0)) Deliver();
            // The four places a hit is scored, each just before the game plays the sound for it (which
            // loses the attacker's address) and then takes the damage, held at ds:FD74, off the target.
            if (Shot != null && Cpu.IP is 0x40EA or 0x411C or 0x41CF or 0x4207 && Cpu.S[Cpu.CS] == 0x1120)
                Shot(Cpu.R[Cpu.DI], Cpu.R[Cpu.BP], Ram[0x1420 + 0xFD74]);
            // The Tank Teleport has found the marker free and is about to move the tank (record in DI).
            if (Teleported != null && Cpu.IP == 0x15C7 && Cpu.S[Cpu.CS] == 0x1120)
                Teleported(Cpu.R[Cpu.DI], Ram[0x1420 + 0xFD76] | Ram[0x1420 + 0xFD77] << 8);
            // About to put the pointer (10 x 10 pixels at DS:SI) on the screen, or into the map's back buffer.
            if (OwnPointer && Cpu.IP is 0xFB09 or 0x0747 && Cpu.S[Cpu.CS] == 0x1120) TakePointer();
            if (NumberEntry.Watches(Cpu.IP) && Cpu.S[Cpu.CS] == 0x1120) Numbers.Watch();
            // The buildings in view have just been stepped on a frame (the routine's return): do the others
            // too, and note it, so that the map can be drawn once for every step.
            // Run faster, the game would animate faster too: let it only on every other pass, or so.
            if (Cpu.IP == 0x2EA5 && Cpu.S[Cpu.CS] == 0x1120) animated = loops++ % (Speed > 1 ? 2 : 1) == 0;     // fast: 15 a second
            // On the passes between, go on to the next cell before this one's frame is changed.
            if (Cpu.IP == 0x2ED2 && Cpu.S[Cpu.CS] == 0x1120 && !animated) Cpu.IP = 0x2EE4;
            if (Cpu.IP == 0x2EFA && Cpu.S[Cpu.CS] == 0x1120 && OwnPointer && animated)
            {
                (animator ??= new Map.GameMap(this)).AnimateOutsideView();
                AnimationSteps++;
            }
            // About to draw a window box: DS:SI gives x, y (pixels), width and height (units of 8).
            if (Cpu.IP == 0xAD43 && Cpu.S[Cpu.CS] == 0x1120) NoteWindow();
            if (Cpu.IP == 0 && Sound != null && IsRolandDriver(Cpu.S[Cpu.CS])) InstallSound();
            else if (Cpu.S[Cpu.CS] == BiosSegment && Cpu.IP < 256) Bios(Cpu.IP);
            else if (!Cpu.Halted) Cpu.Step();
            Count++;
        }
    }

    private void TakePointer()
    {
        var picture = Ram.AsSpan((Cpu.S[Cpu.DS] << 4) + Cpu.R[Cpu.SI], Pointer.Length);
        if (!picture.SequenceEqual(Pointer))
        {
            picture.CopyTo(Pointer);
            PointerVersion++;
        }
        Cpu.IP = Cpu.IP == 0xFB09 ? (ushort)0xFB66 : (ushort)0x07A4;     // carry on past the loop that draws it
    }

    private void NoteWindow()
    {
        ushort ds = Cpu.S[Cpu.DS], si = Cpu.R[Cpu.SI];
        int Value(int o) => Read16(ds, (ushort)(si + o));
        if (Windows.Count >= 16) Windows.RemoveAt(0);
        Windows.Add((new Rectangle(Value(0), Value(2), Value(4) * 8, Value(6) * 8), Count));
    }

    private bool IsRolandDriver(ushort segment)
    {
        int at = (segment << 4) + 5;
        return at + 13 < Ram.Length && Ram.AsSpan(at, 13).SequenceEqual("Roland Driver"u8);
    }

    // The game far-calls the driver's first byte to install it: answer in C# and return.
    private void InstallSound()
    {
        Sound.Install(Cpu.S[Cpu.CS], Cpu.R[Cpu.AX]);
        Cpu.IP = Cpu.Pop();
        Cpu.S[Cpu.CS] = Cpu.Pop();
        Cpu.CF = false;
    }

    public void SetTimerDivisor(int divisor) => pitDivisor = divisor;

    private void Deliver()
    {
        if (timerPending) { timerPending = false; Cpu.Interrupt(8); }
        else if (scancodes.Count > 0) { lastScancode = scancodes.Dequeue(); Cpu.Interrupt(9); }
        else if (mouseMask != 0 && (mouseEvents & mouseMask) != 0) CallMouseHandler();
    }

    // The driver calls the program's handler with a far call; it returns to a stub that restores registers.
    private ushort[] saved;
    private void CallMouseHandler()
    {
        if (saved != null) return;
        saved = Cpu.R.Concat(Cpu.S).Append(Cpu.IP).Append(Cpu.Flags).ToArray();
        int events = mouseEvents & mouseMask;
        mouseEvents = 0;
        Cpu.Push(BiosSegment);
        Cpu.Push(0xFF);                        // return stub
        Cpu.R[Cpu.AX] = (ushort)events;
        Cpu.R[Cpu.BX] = (ushort)mouseButtons;
        Cpu.R[Cpu.CX] = (ushort)mouseX;
        Cpu.R[Cpu.DX] = (ushort)mouseY;
        Cpu.R[Cpu.SI] = (ushort)motionX;
        Cpu.R[Cpu.DI] = (ushort)motionY;
        Cpu.S[Cpu.CS] = mouseSegment;
        Cpu.IP = mouseOffset;
        Cpu.Halted = false;
    }

    // ---- BIOS ----
    private void Bios(int n)
    {
        if (n == 0xFF)
        {
            for (int i = 0; i < 8; i++) Cpu.R[i] = saved[i];
            for (int i = 0; i < 4; i++) Cpu.S[i] = saved[8 + i];
            Cpu.IP = saved[12];
            Cpu.Flags = saved[13];
            saved = null;
            return;
        }

        // Work on the caller's flags, then return as IRET would.
        ushort ip = Cpu.Pop(), cs = Cpu.Pop(), flags = Cpu.Pop();
        bool interruptsWere = Cpu.IF;
        callerCs = cs; callerIp = ip;
        Cpu.Flags = flags;
        bool retry = false;
        switch (n)
        {
            case 0x08:
                {
                    uint ticks = (uint)(Read16(0x40, 0x6C) | Read16(0x40, 0x6E) << 16) + 1;
                    Write16(0x40, 0x6C, (ushort)ticks);
                    Write16(0x40, 0x6E, (ushort)(ticks >> 16));
                    Cpu.Push(flags); Cpu.Push(cs); Cpu.Push(ip);
                    Cpu.IF = false;
                    Cpu.IP = Read16(0, 0x1C * 4);
                    Cpu.S[Cpu.CS] = Read16(0, 0x1C * 4 + 2);
                    return;
                }
            case 0x09:
                if ((lastScancode & 0x80) == 0) keys.Enqueue((ushort)(lastScancode << 8 | (byte)pendingAscii[lastScancode & 0x7F]));
                break;
            case 0x10: Video(); break;
            case 0x11: Cpu.R[Cpu.AX] = Read16(0x40, 0x10); break;
            case 0x12: Cpu.R[Cpu.AX] = 640; break;
            case 0x15: Cpu.CF = true; Cpu.SetR8(4, 0x86); break;
            case 0x16: retry = !Keyboard(); break;
            case 0x1A:
                if (Cpu.R8(4) == 0) { Cpu.R[Cpu.CX] = Read16(0x40, 0x6E); Cpu.R[Cpu.DX] = Read16(0x40, 0x6C); Cpu.SetR8(0, 0); }
                break;
            case 0x20: Dos.Terminate(0); return;
            case 0x21:
                {
                    var outcome = Dos.Call();
                    if (outcome == Dos.Outcome.Switched) return;
                    retry = outcome == Dos.Outcome.Retry;
                }
                break;
            case 0x33: MouseService(); break;
            case SoundCall: Sound.Call(); break;
            case SoundTimer:
                if (Sound.Timer() is { } previous)
                {
                    Cpu.Push(flags); Cpu.Push(cs); Cpu.Push(ip);
                    Cpu.IF = false;
                    Cpu.S[Cpu.CS] = previous.Segment;
                    Cpu.IP = previous.Offset;
                    return;
                }
                break;
            case 0x00: Log($"divide error near {cs:X4}:{ip:X4}"); break;
            case 0x1C: case 0x23: case 0x24: case 0x28: case 0x2F: break;
            default: Log($"unhandled interrupt {n:X2} AX={Cpu.R[Cpu.AX]:X4}"); break;
        }

        if (retry)
        {
            // wait: run the same interrupt again, with interrupts enabled so input can arrive
            Cpu.Push(flags); Cpu.Push(cs); Cpu.Push(ip);
            Cpu.IF = true;
            return;
        }
        Cpu.IP = ip;
        Cpu.S[Cpu.CS] = cs;
        Cpu.IF = interruptsWere || (flags & 0x200) != 0;
        if (n is 0x08 or 0x09) Cpu.Flags = flags;
    }

    private bool Keyboard()
    {
        switch (Cpu.R8(4) & 0x0F)
        {
            case 0:
                if (keys.Count == 0) return false;
                Cpu.R[Cpu.AX] = keys.Dequeue();
                return true;
            case 1:
                Cpu.ZF = keys.Count == 0;
                if (keys.Count > 0) Cpu.R[Cpu.AX] = keys.Peek();
                return true;
            default:
                Cpu.SetR8(0, 0);
                return true;
        }
    }

    public bool HasKey => keys.Count > 0;
    public ushort TakeKey() => keys.Dequeue();

    // ---- video services ----
    private int cursorX, cursorY;
    private void ClearText()
    {
        for (int i = 0; i < 2000; i++) { Ram[0xB8000 + i * 2] = 32; Ram[0xB8001 + i * 2] = 7; }
        cursorX = cursorY = 0;
    }

    public void Teletype(byte c)
    {
        if (Vga.Mode > 3) return;
        if (c == 13) cursorX = 0;
        else if (c == 10) cursorY++;
        else if (c == 8) cursorX = Math.Max(0, cursorX - 1);
        else if (c != 7)
        {
            Ram[0xB8000 + (cursorY * 80 + cursorX) * 2] = c;
            if (++cursorX == 80) { cursorX = 0; cursorY++; }
        }
        if (cursorY >= 25)
        {
            Array.Copy(Ram, 0xB8000 + 160, Ram, 0xB8000, 160 * 24);
            for (int i = 0; i < 80; i++) Ram[0xB8000 + (24 * 80 + i) * 2] = 32;
            cursorY = 24;
        }
    }

    private void Video()
    {
        int ah = Cpu.R8(4), al = Cpu.R8(0);
        switch (ah)
        {
            case 0x00:
                Vga.SetMode(al);
                Write8(0x40, 0x49, (byte)(al & 0x7F));
                if ((al & 0x7F) <= 3) ClearText();
                break;
            case 0x02: cursorX = Cpu.R8(2); cursorY = Cpu.R8(6); break;
            case 0x03: Cpu.R[Cpu.DX] = (ushort)(cursorY << 8 | cursorX); break;
            case 0x0E: Teletype((byte)al); break;
            case 0x0F: Cpu.R[Cpu.AX] = (ushort)((Vga.Mode <= 3 ? 80 : 40) << 8 | Vga.Mode); Cpu.SetR8(7, 0); break;
            case 0x10:
                if (al == 0x10) SetDac(Cpu.R[Cpu.BX], Cpu.R8(6), Cpu.R8(5), Cpu.R8(1));
                else if (al == 0x12)
                    for (int i = 0; i < Cpu.R[Cpu.CX]; i++)
                    {
                        ushort o = (ushort)(Cpu.R[Cpu.DX] + i * 3);
                        SetDac(Cpu.R[Cpu.BX] + i, Read8(Cpu.S[Cpu.ES], o), Read8(Cpu.S[Cpu.ES], (ushort)(o + 1)), Read8(Cpu.S[Cpu.ES], (ushort)(o + 2)));
                    }
                else Log($"unhandled video palette call {al:X2}");
                break;
            case 0x12: Cpu.R[Cpu.BX] = 0x0003; Cpu.R[Cpu.CX] = 0x0009; break;
            case 0x1A: Cpu.SetR8(0, 0x1A); Cpu.R[Cpu.BX] = 0x0008; break;
            case 0x01: case 0x05: case 0x06: case 0x07: case 0x0B: case 0x11: break;
            default: Log($"unhandled video call {ah:X2}"); break;
        }
    }

    private void SetDac(int index, int r, int g, int b)
    {
        Vga.Out(0x3C8, (byte)index);
        Vga.Out(0x3C9, (byte)r);
        Vga.Out(0x3C9, (byte)g);
        Vga.Out(0x3C9, (byte)b);
    }

    // ---- mouse driver ----
    private const ushort GameCursorX = 0x6590;

    // True when the caller is the game's cursor update (INT 33h followed by SAR CX,1 twice).
    private bool GameCursorCaller() => Read16(callerCs, callerIp) == 0xF9D1 && Read16(callerCs, (ushort)(callerIp + 2)) == 0xF9D1;
    private ushort callerCs, callerIp;

    private void MouseService()
    {
        var r = Cpu.R;
        switch (r[Cpu.AX])
        {
            case 0x00: case 0x21: r[Cpu.AX] = 0xFFFF; r[Cpu.BX] = 2; mouseMask = 0; break;
            case 0x01: case 0x02: break;
            case 0x03: r[Cpu.BX] = (ushort)mouseButtons; r[Cpu.CX] = (ushort)mouseX; r[Cpu.DX] = (ushort)mouseY; break;
            case 0x04: mouseX = Math.Clamp((short)r[Cpu.CX], minX, maxX); mouseY = Math.Clamp((short)r[Cpu.DX], minY, maxY); break;
            case 0x05: case 0x06:
                {
                    int b = r[Cpu.BX] & 3;
                    int[] counts = r[Cpu.AX] == 5 ? presses : releases;
                    r[Cpu.AX] = (ushort)mouseButtons;
                    r[Cpu.BX] = (ushort)(b < 3 ? counts[b] : 0);
                    if (b < 3) counts[b] = 0;
                    r[Cpu.CX] = (ushort)mouseX; r[Cpu.DX] = (ushort)mouseY;
                }
                break;
            case 0x07: minX = Math.Min(r[Cpu.CX], r[Cpu.DX]); maxX = Math.Max(r[Cpu.CX], r[Cpu.DX]); break;
            case 0x08: minY = Math.Min(r[Cpu.CX], r[Cpu.DX]); maxY = Math.Max(r[Cpu.CX], r[Cpu.DX]); break;
            case 0x0B:
                if (GameCursorCaller())
                {
                    // The game moves its own cursor by a quarter of the motion; send exactly the distance to the pointer.
                    motionX = (mouseX / 2 - (short)Read16(Cpu.S[Cpu.DS], GameCursorX)) * 4;
                    motionY = (mouseY - (short)Read16(Cpu.S[Cpu.DS], GameCursorX + 2)) * 4;
                }
                r[Cpu.CX] = (ushort)motionX; r[Cpu.DX] = (ushort)motionY; motionX = motionY = 0;
                break;
            case 0x0C: mouseMask = r[Cpu.CX]; mouseSegment = Cpu.S[Cpu.ES]; mouseOffset = r[Cpu.DX]; break;
            case 0x0A: case 0x0F: case 0x10: case 0x13: case 0x1A: case 0x1D: break;
            default: Log($"unhandled mouse call {r[Cpu.AX]:X4}"); break;
        }
    }
}
