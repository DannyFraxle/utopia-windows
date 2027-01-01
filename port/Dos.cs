namespace Utopia;

/// <summary>Enough of DOS to load the game's programs and serve their files.</summary>
public sealed class Dos
{
    public enum Outcome { Done, Retry, Switched }

    private const int FirstSegment = 0x0100, EndSegment = 0xA000;

    private readonly Machine m;
    private readonly string game, save;
    private readonly List<(int Segment, int Paragraphs, int Owner)> blocks = new();
    private readonly Dictionary<int, FileStream> files = new();
    private readonly Stack<(ushort Ss, ushort Sp, ushort Cs, ushort Ip, ushort Flags, int Psp, ushort[] Regs)> parents = new();
    private int psp, exitCode;

    /// <summary>Programs to run, in turn, after the current one ends.</summary>
    public readonly Queue<(string Name, byte[] Tail)> Next = new();
    private ushort dtaSegment, dtaOffset;

    public Dos(Machine machine, string gameDirectory, string saveDirectory)
    {
        m = machine;
        game = Path.GetFullPath(gameDirectory);
        save = Path.GetFullPath(saveDirectory);
    }

    // ---- memory blocks (each block is preceded by one paragraph, as with real MCBs) ----
    private int Allocate(int paragraphs, int owner, out int largest)
    {
        largest = 0;
        int at = FirstSegment;
        foreach (var b in blocks.OrderBy(b => b.Segment).Append((Segment: EndSegment + 1, Paragraphs: 0, Owner: 0)))
        {
            int free = b.Segment - 1 - at - 1;
            if (free >= paragraphs)
            {
                blocks.Add((at + 1, paragraphs, owner));
                return at + 1;
            }
            largest = Math.Max(largest, free);
            at = b.Segment + b.Paragraphs;
        }
        return 0;
    }

    private int LargestFree()
    {
        Allocate(0x10000, 0, out int largest);
        return largest;
    }

    // ---- programs ----
    public void Load(string name, byte[] commandTail = null, ushort environment = 0)
    {
        byte[] file = File.ReadAllBytes(Resolve(name, false));
        int U16(int o) => file[o] | file[o + 1] << 8;
        int header = U16(8) * 16;
        int size = U16(4) * 512 - (U16(2) != 0 ? 512 - U16(2) : 0) - header;

        int env = Allocate(16, 0, out _);
        byte[] envData = System.Text.Encoding.ASCII.GetBytes("PATH=C:\\\0\0\u0001\0C:\\" + name.ToUpperInvariant() + "\0");
        Array.Copy(envData, 0, m.Ram, env * 16, envData.Length);

        int paragraphs = LargestFree();
        if (paragraphs * 16 < size + 256) throw new InvalidOperationException($"not enough memory to load {name}");
        int block = Allocate(paragraphs, 0, out _);
        blocks[blocks.Count - 1] = (block, paragraphs, block);
        int envIndex = blocks.FindIndex(b => b.Segment == env);
        blocks[envIndex] = (env, 16, block);

        int b16 = block * 16;
        Array.Clear(m.Ram, b16, paragraphs * 16);
        m.Ram[b16] = 0xCD; m.Ram[b16 + 1] = 0x20;
        m.Ram[b16 + 2] = unchecked((byte)EndSegment); m.Ram[b16 + 3] = EndSegment >> 8;
        m.Ram[b16 + 0x2C] = (byte)env; m.Ram[b16 + 0x2D] = (byte)(env >> 8);
        commandTail ??= Array.Empty<byte>();
        m.Ram[b16 + 0x80] = (byte)commandTail.Length;
        Array.Copy(commandTail, 0, m.Ram, b16 + 0x81, commandTail.Length);
        m.Ram[b16 + 0x81 + commandTail.Length] = 13;

        int start = block + 0x10;
        Array.Copy(file, header, m.Ram, start * 16, Math.Min(size, file.Length - header));
        for (int i = 0; i < U16(6); i++)
        {
            int at = U16(24) + i * 4;
            int target = (start + U16(at + 2)) * 16 + U16(at);
            int value = (m.Ram[target] | m.Ram[target + 1] << 8) + start;
            m.Ram[target] = (byte)value;
            m.Ram[target + 1] = (byte)(value >> 8);
        }

        psp = block;
        dtaSegment = (ushort)block; dtaOffset = 0x80;
        var cpu = m.Cpu;
        Array.Clear(cpu.R);
        cpu.S[Cpu.DS] = cpu.S[Cpu.ES] = (ushort)block;
        cpu.S[Cpu.SS] = (ushort)(start + U16(14));
        cpu.R[Cpu.SP] = (ushort)U16(16);
        cpu.S[Cpu.CS] = (ushort)(start + U16(22));
        cpu.IP = (ushort)U16(20);
        cpu.IF = true;
    }

    public void Terminate(int code)
    {
        exitCode = code;
        blocks.RemoveAll(b => b.Owner == psp);
        if (parents.Count == 0)
        {
            if (code != 0xFF && Next.TryDequeue(out var next)) Load(next.Name, next.Tail);
            else m.Exited = true;
            return;
        }
        var p = parents.Pop();
        var cpu = m.Cpu;
        Array.Copy(p.Regs, cpu.R, 8);
        cpu.S[Cpu.DS] = p.Regs[8];
        cpu.S[Cpu.ES] = p.Regs[9];
        cpu.S[Cpu.SS] = p.Ss; cpu.R[Cpu.SP] = p.Sp;
        cpu.S[Cpu.CS] = p.Cs; cpu.IP = p.Ip;
        cpu.Flags = p.Flags;
        cpu.CF = false;
        cpu.IF = true;
        psp = p.Psp;
    }

    // ---- files ----
    private string Resolve(string dosName, bool forWrite)
    {
        string name = dosName.Replace('/', '\\');
        if (name.Length > 1 && name[1] == ':') name = name[2..];
        name = name.TrimStart('\\');
        if (name.StartsWith("utopia\\", StringComparison.OrdinalIgnoreCase)) name = name[7..];
        if (name.Split('\\').Contains("..")) throw new UnauthorizedAccessException(dosName);
        string saved = Path.Combine(save, name), original = Path.Combine(game, name);
        if (forWrite)
        {
            // never modify the game folder: writes go to the save folder
            Directory.CreateDirectory(Path.GetDirectoryName(saved));
            if (!File.Exists(saved) && File.Exists(original)) File.Copy(original, saved);
            return saved;
        }
        return File.Exists(saved) ? saved : original;
    }

    private string DosString(ushort segment, ushort offset)
    {
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < 128; i++)
        {
            byte c = m.Read8(segment, (ushort)(offset + i));
            if (c == 0) break;
            text.Append((char)c);
        }
        return text.ToString();
    }

    private void Fail(int error)
    {
        m.Cpu.CF = true;
        m.Cpu.R[Cpu.AX] = (ushort)error;
    }

    private void Open(string name, FileMode mode, bool write)
    {
        try
        {
            var stream = new FileStream(Resolve(name, write), mode, write ? FileAccess.ReadWrite : FileAccess.Read, FileShare.ReadWrite);
            int handle = 5;
            while (files.ContainsKey(handle)) handle++;
            files[handle] = stream;
            m.Cpu.R[Cpu.AX] = (ushort)handle;
            m.Cpu.CF = false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            m.Log($"cannot open {name}: {e.GetType().Name}");
            Fail(2);
        }
    }

    public Outcome Call()
    {
        var cpu = m.Cpu;
        var r = cpu.R;
        int ah = cpu.R8(4), al = cpu.R8(0);
        ushort ds = cpu.S[Cpu.DS], es = cpu.S[Cpu.ES];
        switch (ah)
        {
            case 0x00: Terminate(0); return Outcome.Switched;
            case 0x01: case 0x07: case 0x08:
                if (!m.HasKey) return Outcome.Retry;
                cpu.SetR8(0, m.TakeKey());
                break;
            case 0x02: m.Teletype(cpu.R8(2)); break;
            case 0x06:
                if (cpu.R8(2) != 0xFF) m.Teletype(cpu.R8(2));
                else if (m.HasKey) { cpu.SetR8(0, m.TakeKey()); cpu.ZF = false; }
                else { cpu.SetR8(0, 0); cpu.ZF = true; }
                break;
            case 0x09:
                for (ushort o = r[Cpu.DX]; m.Read8(ds, o) != '$'; o++) m.Teletype(m.Read8(ds, o));
                break;
            case 0x0B: cpu.SetR8(0, m.HasKey ? 0xFF : 0); break;
            case 0x0C: while (m.HasKey) m.TakeKey(); break;
            case 0x0E: cpu.SetR8(0, 3); break;
            case 0x19: cpu.SetR8(0, 2); break;
            case 0x1A: dtaSegment = ds; dtaOffset = r[Cpu.DX]; break;
            case 0x25: m.Write16(0, (ushort)(al * 4), r[Cpu.DX]); m.Write16(0, (ushort)(al * 4 + 2), ds); break;
            case 0x2A: { var t = DateTime.Now; r[Cpu.CX] = (ushort)t.Year; r[Cpu.DX] = (ushort)(t.Month << 8 | t.Day); cpu.SetR8(0, (int)t.DayOfWeek); } break;
            case 0x2C: { var t = DateTime.Now; r[Cpu.CX] = (ushort)(t.Hour << 8 | t.Minute); r[Cpu.DX] = (ushort)(t.Second << 8 | t.Millisecond / 10); } break;
            case 0x2F: cpu.S[Cpu.ES] = dtaSegment; r[Cpu.BX] = dtaOffset; break;
            case 0x30: r[Cpu.AX] = 0x0005; r[Cpu.BX] = 0; r[Cpu.CX] = 0; break;
            case 0x33: cpu.SetR8(2, 0); break;
            case 0x35: r[Cpu.BX] = m.Read16(0, (ushort)(al * 4)); cpu.S[Cpu.ES] = m.Read16(0, (ushort)(al * 4 + 2)); break;
            case 0x3B: cpu.CF = false; break;
            case 0x3C: Open(DosString(ds, r[Cpu.DX]), FileMode.Create, true); break;
            case 0x3D:
                Open(DosString(ds, r[Cpu.DX]), (al & 3) == 0 ? FileMode.Open : FileMode.OpenOrCreate, (al & 3) != 0);
                break;
            case 0x3E:
                if (files.Remove(r[Cpu.BX], out var closing)) closing.Dispose();
                cpu.CF = false;
                break;
            case 0x3F:
                {
                    if (!files.TryGetValue(r[Cpu.BX], out var f)) { r[Cpu.AX] = 0; cpu.CF = false; break; }
                    var buffer = new byte[r[Cpu.CX]];
                    int n = f.ReadAtLeast(buffer, buffer.Length, false);
                    for (int i = 0; i < n; i++) m.Write8(ds, (ushort)(r[Cpu.DX] + i), buffer[i]);
                    r[Cpu.AX] = (ushort)n;
                    cpu.CF = false;
                }
                break;
            case 0x40:
                {
                    var buffer = new byte[r[Cpu.CX]];
                    for (int i = 0; i < buffer.Length; i++) buffer[i] = m.Read8(ds, (ushort)(r[Cpu.DX] + i));
                    if (r[Cpu.BX] is 1 or 2) foreach (byte c in buffer) m.Teletype(c);
                    else if (files.TryGetValue(r[Cpu.BX], out var f))
                    {
                        if (!f.CanWrite) { Fail(5); break; }
                        if (buffer.Length == 0) f.SetLength(f.Position); else f.Write(buffer);
                    }
                    else { Fail(6); break; }
                    r[Cpu.AX] = (ushort)buffer.Length;
                    cpu.CF = false;
                }
                break;
            case 0x42:
                {
                    if (!files.TryGetValue(r[Cpu.BX], out var f)) { Fail(6); break; }
                    long offset = (int)(r[Cpu.CX] << 16 | r[Cpu.DX]);
                    long position = f.Seek(offset, (SeekOrigin)al);
                    r[Cpu.AX] = (ushort)position;
                    r[Cpu.DX] = (ushort)(position >> 16);
                    cpu.CF = false;
                }
                break;
            case 0x43:
                if (File.Exists(Resolve(DosString(ds, r[Cpu.DX]), false))) { r[Cpu.CX] = 0x20; cpu.CF = false; }
                else Fail(2);
                break;
            case 0x44: r[Cpu.DX] = (ushort)(r[Cpu.BX] < 3 ? 0x80D3 : 0x0002); cpu.CF = false; break;
            case 0x47: m.Write8(ds, r[Cpu.SI], 0); cpu.CF = false; break;
            case 0x48:
                {
                    int segment = Allocate(r[Cpu.BX], psp, out int largest);
                    if (segment == 0) { Fail(8); r[Cpu.BX] = (ushort)largest; }
                    else { r[Cpu.AX] = (ushort)segment; cpu.CF = false; }
                }
                break;
            case 0x49: blocks.RemoveAll(b => b.Segment == es); cpu.CF = false; break;
            case 0x4A:
                {
                    int i = blocks.FindIndex(b => b.Segment == es);
                    if (i < 0) { Fail(9); break; }
                    int limit = blocks.Where(b => b.Segment > es).Select(b => b.Segment - 1).Append(EndSegment).Min() - es;
                    if (r[Cpu.BX] > limit) { Fail(8); r[Cpu.BX] = (ushort)limit; break; }
                    blocks[i] = (es, r[Cpu.BX], blocks[i].Owner);
                    cpu.CF = false;
                }
                break;
            case 0x4B:
                {
                    string name = DosString(ds, r[Cpu.DX]);
                    ushort tailOffset = m.Read16(es, (ushort)(r[Cpu.BX] + 2)), tailSegment = m.Read16(es, (ushort)(r[Cpu.BX] + 4));
                    var tail = new byte[Math.Min(126, (int)m.Read8(tailSegment, tailOffset))];
                    for (int i = 0; i < tail.Length; i++) tail[i] = m.Read8(tailSegment, (ushort)(tailOffset + 1 + i));
                    if (!File.Exists(Resolve(name, false))) { Fail(2); break; }
                    // the interrupt frame has been popped, so the registers are the caller's
                    ushort ip = m.Read16(cpu.S[Cpu.SS], (ushort)(r[Cpu.SP] - 6)), cs = m.Read16(cpu.S[Cpu.SS], (ushort)(r[Cpu.SP] - 4));
                    var regs = r.Append(ds).Append(es).ToArray();
                    parents.Push((cpu.S[Cpu.SS], r[Cpu.SP], cs, ip, cpu.Flags, psp, regs));
                    Console.Error.WriteLine($"exec {name} [{Convert.ToHexString(tail)}]");
                    Load(name, tail);
                }
                return Outcome.Switched;
            case 0x4C: Terminate(al); return Outcome.Switched;
            case 0x4D: r[Cpu.AX] = (ushort)exitCode; cpu.CF = false; break;
            case 0x50: psp = r[Cpu.BX]; break;
            case 0x51: case 0x62: r[Cpu.BX] = (ushort)psp; break;
            default:
                m.Log($"unhandled DOS call {r[Cpu.AX]:X4}");
                Fail(1);
                break;
        }
        return Outcome.Done;
    }
}
