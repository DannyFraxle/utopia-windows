namespace Utopia;

/// <summary>Real-mode 8086 interpreter with the 80186 additions.</summary>
public sealed class Cpu
{
    public const int AX = 0, CX = 1, DX = 2, BX = 3, SP = 4, BP = 5, SI = 6, DI = 7;
    public const int ES = 0, CS = 1, SS = 2, DS = 3;

    public readonly ushort[] R = new ushort[8];
    public readonly ushort[] S = new ushort[4];
    public ushort IP;
    public bool CF, PF, AF, ZF, SF, TF, IF = true, DF, OF;
    public bool Halted;
    public bool InterruptShadow;   // no interrupt between loading SS and SP

    private readonly Machine m;
    private int segOverride, rep;
    private int mod, reg, rm, ea, eaSeg;

    public Cpu(Machine machine) => m = machine;

    public byte R8(int i) => i < 4 ? (byte)R[i] : (byte)(R[i - 4] >> 8);
    public void SetR8(int i, int v)
    {
        if (i < 4) R[i] = (ushort)((R[i] & 0xFF00) | (v & 0xFF));
        else R[i - 4] = (ushort)((R[i - 4] & 0x00FF) | (v << 8));
    }

    public ushort Flags
    {
        get => (ushort)(0x0002 | (CF ? 1 : 0) | (PF ? 4 : 0) | (AF ? 16 : 0) | (ZF ? 64 : 0) | (SF ? 128 : 0)
                        | (TF ? 256 : 0) | (IF ? 512 : 0) | (DF ? 1024 : 0) | (OF ? 2048 : 0));
        set
        {
            CF = (value & 1) != 0; PF = (value & 4) != 0; AF = (value & 16) != 0; ZF = (value & 64) != 0;
            SF = (value & 128) != 0; TF = (value & 256) != 0; IF = (value & 512) != 0;
            DF = (value & 1024) != 0; OF = (value & 2048) != 0;
        }
    }

    private byte Fetch() => m.Read8(S[CS], IP++);
    private ushort Fetch16() { int lo = Fetch(); return (ushort)(lo | Fetch() << 8); }

    public void Push(int v) { R[SP] -= 2; m.Write16(S[SS], R[SP], (ushort)v); }
    public ushort Pop() { ushort v = m.Read16(S[SS], R[SP]); R[SP] += 2; return v; }

    public void Interrupt(int n)
    {
        Halted = false;
        Push(Flags); Push(S[CS]); Push(IP);
        IF = false; TF = false;
        IP = m.Read16(0, (ushort)(n * 4));
        S[CS] = m.Read16(0, (ushort)(n * 4 + 2));
    }

    private ushort DataSeg(int def) => S[segOverride >= 0 ? segOverride : def];

    private void ModRm()
    {
        int b = Fetch();
        mod = b >> 6; reg = (b >> 3) & 7; rm = b & 7;
        if (mod == 3) return;
        int def = DS, a = 0;
        switch (rm)
        {
            case 0: a = R[BX] + R[SI]; break;
            case 1: a = R[BX] + R[DI]; break;
            case 2: a = R[BP] + R[SI]; def = SS; break;
            case 3: a = R[BP] + R[DI]; def = SS; break;
            case 4: a = R[SI]; break;
            case 5: a = R[DI]; break;
            case 6:
                if (mod == 0) a = Fetch16(); else { a = R[BP]; def = SS; }
                break;
            case 7: a = R[BX]; break;
        }
        if (mod == 1) a += (sbyte)Fetch();
        else if (mod == 2) a += Fetch16();
        ea = a & 0xFFFF;
        eaSeg = DataSeg(def);
    }

    private int GetRm(bool w) => mod == 3 ? (w ? R[rm] : R8(rm))
        : w ? m.Read16((ushort)eaSeg, (ushort)ea) : m.Read8((ushort)eaSeg, (ushort)ea);

    private void SetRm(bool w, int v)
    {
        if (mod == 3) { if (w) R[rm] = (ushort)v; else SetR8(rm, v); }
        else if (w) m.Write16((ushort)eaSeg, (ushort)ea, (ushort)v);
        else m.Write8((ushort)eaSeg, (ushort)ea, (byte)v);
    }

    private int GetReg(bool w) => w ? R[reg] : R8(reg);
    private void SetReg(bool w, int v) { if (w) R[reg] = (ushort)v; else SetR8(reg, v); }

    private void Szp(int r, bool w)
    {
        r &= w ? 0xFFFF : 0xFF;
        ZF = r == 0;
        SF = (r & (w ? 0x8000 : 0x80)) != 0;
        PF = (System.Numerics.BitOperations.PopCount((uint)(r & 0xFF)) & 1) == 0;
    }

    private int Add(int a, int b, int c, bool w)
    {
        int r = a + b + c, sign = w ? 0x8000 : 0x80, mask = w ? 0xFFFF : 0xFF;
        CF = r > mask;
        OF = ((a ^ r) & (b ^ r) & sign) != 0;
        AF = ((a ^ b ^ r) & 0x10) != 0;
        Szp(r, w);
        return r & mask;
    }

    private int Sub(int a, int b, int c, bool w)
    {
        int r = a - b - c, sign = w ? 0x8000 : 0x80, mask = w ? 0xFFFF : 0xFF;
        CF = r < 0;
        OF = ((a ^ b) & (a ^ r) & sign) != 0;
        AF = ((a ^ b ^ r) & 0x10) != 0;
        Szp(r, w);
        return r & mask;
    }

    private int Logic(int r, bool w) { CF = OF = AF = false; Szp(r, w); return r & (w ? 0xFFFF : 0xFF); }

    private int Alu(int op, int a, int b, bool w) => op switch
    {
        0 => Add(a, b, 0, w),
        1 => Logic(a | b, w),
        2 => Add(a, b, CF ? 1 : 0, w),
        3 => Sub(a, b, CF ? 1 : 0, w),
        4 => Logic(a & b, w),
        5 => Sub(a, b, 0, w),
        6 => Logic(a ^ b, w),
        _ => Sub(a, b, 0, w),
    };

    private int Inc(int v, bool w) { bool c = CF; int r = Add(v, 1, 0, w); CF = c; return r; }
    private int Dec(int v, bool w) { bool c = CF; int r = Sub(v, 1, 0, w); CF = c; return r; }

    private int Shift(int op, int v, int count, bool w)
    {
        count &= 31;
        if (count == 0) return v;
        int sign = w ? 0x8000 : 0x80, mask = w ? 0xFFFF : 0xFF;
        for (int i = 0; i < count; i++)
        {
            bool high = (v & sign) != 0, low = (v & 1) != 0;
            switch (op)
            {
                case 0: v = (v << 1 | (high ? 1 : 0)) & mask; CF = high; break;            // ROL
                case 1: v = v >> 1 | (low ? sign : 0); CF = low; break;                    // ROR
                case 2: v = (v << 1 | (CF ? 1 : 0)) & mask; CF = high; break;              // RCL
                case 3: v = v >> 1 | (CF ? sign : 0); CF = low; break;                     // RCR
                case 4: case 6: v = (v << 1) & mask; CF = high; break;                     // SHL
                case 5: v >>= 1; CF = low; break;                                          // SHR
                case 7: v = v >> 1 | (v & sign); CF = low; break;                          // SAR
            }
        }
        OF = op is 0 or 2 or 4 or 6 ? ((v & sign) != 0) != CF : ((v ^ (v << 1)) & sign) != 0;
        if (op >= 4) Szp(v, w);
        return v;
    }

    private bool Condition(int c)
    {
        bool r = (c >> 1) switch
        {
            0 => OF,
            1 => CF,
            2 => ZF,
            3 => CF || ZF,
            4 => SF,
            5 => PF,
            6 => SF != OF,
            _ => ZF || SF != OF,
        };
        return (c & 1) != 0 ? !r : r;
    }

    private void JumpShort(bool take) { sbyte d = (sbyte)Fetch(); if (take) IP = (ushort)(IP + d); }

    private void StringOp(int op)
    {
        bool w = (op & 1) != 0;
        int step = (DF ? -1 : 1) * (w ? 2 : 1);
        ushort src = DataSeg(DS);
        while (true)
        {
            if (rep != 0 && R[CX] == 0) return;
            switch (op & 0xFE)
            {
                case 0xA4:
                    if (w) m.Write16(S[ES], R[DI], m.Read16(src, R[SI])); else m.Write8(S[ES], R[DI], m.Read8(src, R[SI]));
                    R[SI] = (ushort)(R[SI] + step); R[DI] = (ushort)(R[DI] + step); break;
                case 0xA6:
                    Sub(w ? m.Read16(src, R[SI]) : m.Read8(src, R[SI]), w ? m.Read16(S[ES], R[DI]) : m.Read8(S[ES], R[DI]), 0, w);
                    R[SI] = (ushort)(R[SI] + step); R[DI] = (ushort)(R[DI] + step); break;
                case 0xAA:
                    if (w) m.Write16(S[ES], R[DI], R[AX]); else m.Write8(S[ES], R[DI], (byte)R[AX]);
                    R[DI] = (ushort)(R[DI] + step); break;
                case 0xAC:
                    if (w) R[AX] = m.Read16(src, R[SI]); else SetR8(0, m.Read8(src, R[SI]));
                    R[SI] = (ushort)(R[SI] + step); break;
                case 0xAE:
                    Sub(w ? R[AX] : R8(0), w ? m.Read16(S[ES], R[DI]) : m.Read8(S[ES], R[DI]), 0, w);
                    R[DI] = (ushort)(R[DI] + step); break;
            }
            if (rep == 0) return;
            R[CX]--;
            if ((op & 0xF6) == 0xA6 && ZF != (rep == 0xF3)) return;   // CMPS and SCAS stop on the condition
        }
    }

    public void Step()
    {
        InterruptShadow = false;
        segOverride = -1;
        rep = 0;
        ushort start = IP;
        int op;
        while (true)
        {
            op = Fetch();
            if (op is 0x26 or 0x2E or 0x36 or 0x3E) segOverride = (op >> 3) & 3;
            else if (op is 0xF2 or 0xF3) rep = op;
            else if (op != 0xF0) break;
        }

        if (op < 0x40 && (op & 7) < 6)
        {
            int f = op >> 3;
            bool w = (op & 1) != 0;
            switch (op & 7)
            {
                case 0: case 1:
                    ModRm(); { int r = Alu(f, GetRm(w), GetReg(w), w); if (f != 7) SetRm(w, r); } break;
                case 2: case 3:
                    ModRm(); { int r = Alu(f, GetReg(w), GetRm(w), w); if (f != 7) SetReg(w, r); } break;
                default:
                    {
                        int r = Alu(f, w ? R[AX] : R8(0), w ? Fetch16() : Fetch(), w);
                        if (f != 7) { if (w) R[AX] = (ushort)r; else SetR8(0, r); }
                    }
                    break;
            }
            return;
        }

        switch (op)
        {
            case 0x06: case 0x0E: case 0x16: case 0x1E: Push(S[op >> 3]); break;
            case 0x07: case 0x17: case 0x1F: S[op >> 3] = Pop(); InterruptShadow = op == 0x17; break;
            case 0x27: case 0x2F:
                {
                    int al = R8(0), old = al; bool oldC = CF, sub = op == 0x2F;
                    if ((al & 15) > 9 || AF) { al += sub ? -6 : 6; AF = true; } else AF = false;
                    if (old > 0x99 || oldC) { al += sub ? -0x60 : 0x60; CF = true; } else CF = false;
                    SetR8(0, al); Szp(al, false);
                }
                break;
            case 0x37: case 0x3F:
                if ((R8(0) & 15) > 9 || AF)
                {
                    int d = op == 0x37 ? 1 : -1;
                    SetR8(0, R8(0) + 6 * d); SetR8(4, R8(4) + d); AF = CF = true;
                }
                else AF = CF = false;
                SetR8(0, R8(0) & 15);
                break;
            case >= 0x40 and <= 0x47: R[op & 7] = (ushort)Inc(R[op & 7], true); break;
            case >= 0x48 and <= 0x4F: R[op & 7] = (ushort)Dec(R[op & 7], true); break;
            case >= 0x50 and <= 0x57: Push(R[op & 7]); break;
            case >= 0x58 and <= 0x5F: R[op & 7] = Pop(); break;
            case 0x60:
                {
                    ushort sp = R[SP];
                    for (int i = 0; i < 8; i++) Push(i == SP ? sp : R[i]);
                }
                break;
            case 0x61:
                for (int i = 7; i >= 0; i--) { ushort v = Pop(); if (i != SP) R[i] = v; }
                break;
            case 0x68: Push(Fetch16()); break;
            case 0x6A: Push((sbyte)Fetch()); break;
            case 0x69: case 0x6B:
                {
                    ModRm();
                    int a = (short)GetRm(true), b = op == 0x69 ? (short)Fetch16() : (sbyte)Fetch(), r = a * b;
                    R[reg] = (ushort)r; CF = OF = r != (short)r;
                }
                break;
            case >= 0x70 and <= 0x7F: JumpShort(Condition(op & 15)); break;
            case 0x80: case 0x81: case 0x82: case 0x83:
                {
                    bool w = op is 0x81 or 0x83;
                    ModRm();
                    int a = GetRm(w);
                    int b = op == 0x81 ? Fetch16() : op == 0x83 ? (ushort)(sbyte)Fetch() : Fetch();
                    int r = Alu(reg, a, b, w);
                    if (reg != 7) SetRm(w, r);
                }
                break;
            case 0x84: case 0x85: { bool w = op == 0x85; ModRm(); Logic(GetRm(w) & GetReg(w), w); } break;
            case 0x86: case 0x87: { bool w = op == 0x87; ModRm(); int a = GetRm(w); SetRm(w, GetReg(w)); SetReg(w, a); } break;
            case 0x88: case 0x89: ModRm(); SetRm(op == 0x89, GetReg(op == 0x89)); break;
            case 0x8A: case 0x8B: ModRm(); SetReg(op == 0x8B, GetRm(op == 0x8B)); break;
            case 0x8C: ModRm(); SetRm(true, S[reg & 3]); break;
            case 0x8D: ModRm(); R[reg] = (ushort)ea; break;
            case 0x8E: ModRm(); S[reg & 3] = (ushort)GetRm(true); InterruptShadow = (reg & 3) == SS; break;
            case 0x8F: ModRm(); SetRm(true, Pop()); break;
            case >= 0x90 and <= 0x97: (R[AX], R[op & 7]) = (R[op & 7], R[AX]); break;
            case 0x98: R[AX] = (ushort)(sbyte)R[AX]; break;
            case 0x99: R[DX] = (ushort)((R[AX] & 0x8000) != 0 ? 0xFFFF : 0); break;
            case 0x9A:
                {
                    ushort off = Fetch16(), seg = Fetch16();
                    Push(S[CS]); Push(IP); S[CS] = seg; IP = off;
                }
                break;
            case 0x9B: break;
            case 0x9C: Push(Flags); break;
            case 0x9D: Flags = Pop(); break;
            case 0x9E: Flags = (ushort)((Flags & 0xFF00) | R8(4)); break;
            case 0x9F: SetR8(4, Flags); break;
            case 0xA0: SetR8(0, m.Read8(DataSeg(DS), Fetch16())); break;
            case 0xA1: R[AX] = m.Read16(DataSeg(DS), Fetch16()); break;
            case 0xA2: m.Write8(DataSeg(DS), Fetch16(), (byte)R[AX]); break;
            case 0xA3: m.Write16(DataSeg(DS), Fetch16(), R[AX]); break;
            case >= 0xA4 and <= 0xA7: StringOp(op); break;
            case 0xA8: Logic(R8(0) & Fetch(), false); break;
            case 0xA9: Logic(R[AX] & Fetch16(), true); break;
            case >= 0xAA and <= 0xAF: StringOp(op); break;
            case >= 0xB0 and <= 0xB7: SetR8(op & 7, Fetch()); break;
            case >= 0xB8 and <= 0xBF: R[op & 7] = Fetch16(); break;
            case 0xC0: case 0xC1: case 0xD0: case 0xD1: case 0xD2: case 0xD3:
                {
                    bool w = (op & 1) != 0;
                    ModRm();
                    int v = GetRm(w);
                    int count = op < 0xD0 ? Fetch() : op < 0xD2 ? 1 : R8(1);
                    SetRm(w, Shift(reg, v, count, w));
                }
                break;
            case 0xC2: { ushort n = Fetch16(); IP = Pop(); R[SP] += n; } break;
            case 0xC3: IP = Pop(); break;
            case 0xC4: case 0xC5:
                ModRm();
                R[reg] = m.Read16((ushort)eaSeg, (ushort)ea);
                S[op == 0xC4 ? ES : DS] = m.Read16((ushort)eaSeg, (ushort)(ea + 2));
                break;
            case 0xC6: ModRm(); SetRm(false, Fetch()); break;
            case 0xC7: ModRm(); SetRm(true, Fetch16()); break;
            case 0xC8:
                {
                    ushort size = Fetch16(); int level = Fetch() & 31;
                    Push(R[BP]);
                    ushort frame = R[SP];
                    for (int i = 1; i < level; i++) { R[BP] -= 2; Push(m.Read16(S[SS], R[BP])); }
                    if (level > 0) Push(frame);
                    R[BP] = frame; R[SP] -= size;
                }
                break;
            case 0xC9: R[SP] = R[BP]; R[BP] = Pop(); break;
            case 0xCA: { ushort n = Fetch16(); IP = Pop(); S[CS] = Pop(); R[SP] += n; } break;
            case 0xCB: IP = Pop(); S[CS] = Pop(); break;
            case 0xCC: Interrupt(3); break;
            case 0xCD: Interrupt(Fetch()); break;
            case 0xCE: if (OF) Interrupt(4); break;
            case 0xCF: IP = Pop(); S[CS] = Pop(); Flags = Pop(); break;
            case 0xD4:
                {
                    int b = Fetch(), al = R8(0);
                    if (b == 0) { Interrupt(0); break; }
                    SetR8(4, al / b); SetR8(0, al % b); Szp(R8(0), false);
                }
                break;
            case 0xD5: { int b = Fetch(); R[AX] = (byte)(R8(0) + R8(4) * b); Szp(R8(0), false); } break;
            case 0xD7: SetR8(0, m.Read8(DataSeg(DS), (ushort)(R[BX] + R8(0)))); break;
            case >= 0xD8 and <= 0xDF: ModRm(); break;                                   // no coprocessor
            case 0xE0: case 0xE1: case 0xE2:
                R[CX]--;
                JumpShort(R[CX] != 0 && (op == 0xE2 || ZF == (op == 0xE1)));
                break;
            case 0xE3: JumpShort(R[CX] == 0); break;
            case 0xE4: SetR8(0, m.In(Fetch())); break;
            case 0xE5: { int p = Fetch(); R[AX] = (ushort)(m.In(p) | m.In(p + 1) << 8); } break;
            case 0xE6: m.Out(Fetch(), R8(0)); break;
            case 0xE7: { int p = Fetch(); m.Out(p, R8(0)); m.Out(p + 1, R8(4)); } break;
            case 0xE8: { ushort d = Fetch16(); Push(IP); IP += d; } break;
            case 0xE9: { ushort d = Fetch16(); IP += d; } break;
            case 0xEA: { ushort off = Fetch16(), seg = Fetch16(); IP = off; S[CS] = seg; } break;
            case 0xEB: JumpShort(true); break;
            case 0xEC: SetR8(0, m.In(R[DX])); break;
            case 0xED: R[AX] = (ushort)(m.In(R[DX]) | m.In(R[DX] + 1) << 8); break;
            case 0xEE: m.Out(R[DX], R8(0)); break;
            case 0xEF: m.Out(R[DX], R8(0)); m.Out(R[DX] + 1, R8(4)); break;
            case 0xF4: Halted = true; break;
            case 0xF5: CF = !CF; break;
            case 0xF6: case 0xF7: Group3(op == 0xF7); break;
            case 0xF8: CF = false; break;
            case 0xF9: CF = true; break;
            case 0xFA: IF = false; break;
            case 0xFB: IF = true; break;
            case 0xFC: DF = false; break;
            case 0xFD: DF = true; break;
            case 0xFE: case 0xFF: Group5(op == 0xFF); break;
            default:
                m.Log($"unknown opcode {op:X2} at {S[CS]:X4}:{start:X4}");
                break;
        }
    }

    private void Group3(bool w)
    {
        ModRm();
        int v = GetRm(w);
        switch (reg)
        {
            case 0: case 1: Logic(v & (w ? Fetch16() : Fetch()), w); break;
            case 2: SetRm(w, ~v); break;
            case 3: SetRm(w, Sub(0, v, 0, w)); break;
            case 4:
                if (w) { uint r = (uint)R[AX] * (uint)v; R[AX] = (ushort)r; R[DX] = (ushort)(r >> 16); CF = OF = R[DX] != 0; }
                else { R[AX] = (ushort)(R8(0) * v); CF = OF = R8(4) != 0; }
                break;
            case 5:
                if (w) { int r = (short)R[AX] * (short)v; R[AX] = (ushort)r; R[DX] = (ushort)(r >> 16); CF = OF = r != (short)r; }
                else { int r = (sbyte)R8(0) * (sbyte)v; R[AX] = (ushort)r; CF = OF = r != (sbyte)r; }
                break;
            case 6:
                {
                    if (v == 0) { Interrupt(0); return; }
                    uint n = w ? (uint)(R[DX] << 16 | R[AX]) : R[AX];
                    uint q = n / (uint)v, rem = n % (uint)v;
                    if (q > (w ? 0xFFFFu : 0xFFu)) { Interrupt(0); return; }
                    if (w) { R[AX] = (ushort)q; R[DX] = (ushort)rem; } else R[AX] = (ushort)(q | rem << 8);
                }
                break;
            case 7:
                {
                    int d = w ? (short)v : (sbyte)v;
                    if (d == 0) { Interrupt(0); return; }
                    long n = w ? (int)(R[DX] << 16 | R[AX]) : (short)R[AX];
                    long q = n / d, rem = n % d;
                    if (q > (w ? 32767 : 127) || q < (w ? -32768 : -128)) { Interrupt(0); return; }
                    if (w) { R[AX] = (ushort)q; R[DX] = (ushort)rem; } else R[AX] = (ushort)((q & 0xFF) | (rem & 0xFF) << 8);
                }
                break;
        }
    }

    private void Group5(bool w)
    {
        ModRm();
        int v = (reg is 3 or 5) ? 0 : GetRm(w);
        switch (reg)
        {
            case 0: SetRm(w, Inc(v, w)); break;
            case 1: SetRm(w, Dec(v, w)); break;
            case 2: Push(IP); IP = (ushort)v; break;
            case 4: IP = (ushort)v; break;
            case 3: case 5:
                {
                    ushort off = m.Read16((ushort)eaSeg, (ushort)ea), seg = m.Read16((ushort)eaSeg, (ushort)(ea + 2));
                    if (reg == 3) { Push(S[CS]); Push(IP); }
                    IP = off; S[CS] = seg;
                }
                break;
            default: Push(v); break;
        }
    }
}
