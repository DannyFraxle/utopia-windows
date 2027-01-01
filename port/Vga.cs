namespace Utopia;

/// <summary>The parts of a VGA card the game uses: planar memory, its registers and the DAC.</summary>
public sealed class Vga
{
    public readonly byte[][] Plane = { new byte[65536], new byte[65536], new byte[65536], new byte[65536] };
    public int Mode = 3;
    public readonly uint[] Dac = new uint[256];

    private readonly byte[] seq = new byte[8], gc = new byte[16], crtc = new byte[32], atr = new byte[32];
    private readonly byte[] latch = new byte[4], rgb = new byte[3];
    private int seqIndex, gcIndex, crtcIndex, atrIndex, dacWrite, dacRead, dacPhase;
    private bool atrData;

    public void SetMode(int mode)
    {
        Mode = mode & 0x7F;
        foreach (var p in Plane) if ((mode & 0x80) == 0) Array.Clear(p);
        Array.Clear(gc); Array.Clear(crtc);
        seq[2] = 0x0F; seq[4] = (byte)(Mode == 0x13 ? 0x0E : 0x06);
        gc[8] = 0xFF;
        crtc[0x13] = (byte)(Mode == 0x13 || Mode == 0x0D ? 40 / (Mode == 0x0D ? 2 : 1) : 40);
        if (Mode == 0x0D) crtc[0x13] = 20;
        for (int i = 0; i < 16; i++) atr[i] = (byte)i;
        for (int i = 0; i < 64; i++)          // the 64 EGA colours
        {
            int r = ((i >> 2 & 1) * 2 + (i >> 5 & 1)) * 85, g = ((i >> 1 & 1) * 2 + (i >> 4 & 1)) * 85,
                b = ((i & 1) * 2 + (i >> 3 & 1)) * 85;
            Dac[i] = 0xFF000000u | (uint)(r << 16 | g << 8 | b);
        }
        if (Mode is 0x0D or 0x0E or 0x10 or 0x12)
        {
            int[] def = { 0, 1, 2, 3, 4, 5, 20, 7, 56, 57, 58, 59, 60, 61, 62, 63 };
            for (int i = 0; i < 16; i++) atr[i] = (byte)def[i];
        }
    }

    public byte Read(int offset)
    {
        if ((seq[4] & 8) != 0) return Plane[offset & 3][offset & 0xFFFC];
        for (int p = 0; p < 4; p++) latch[p] = Plane[p][offset];
        if ((gc[5] & 8) == 0) return latch[gc[4] & 3];
        int result = 0xFF;
        for (int p = 0; p < 4; p++)
            if ((gc[7] >> p & 1) != 0) result &= ~(latch[p] ^ ((gc[2] >> p & 1) != 0 ? 0xFF : 0));
        return (byte)result;
    }

    public void Write(int offset, byte value)
    {
        if ((seq[4] & 8) != 0)
        {
            if ((seq[2] >> (offset & 3) & 1) != 0) Plane[offset & 3][offset & 0xFFFC] = value;
            return;
        }
        int writeMode = gc[5] & 3, mask = gc[8], rotate = gc[3] & 7, func = gc[3] >> 3 & 3;
        int rotated = (value >> rotate | value << (8 - rotate)) & 0xFF;
        if (writeMode == 3) mask &= rotated;
        for (int p = 0; p < 4; p++)
        {
            if ((seq[2] >> p & 1) == 0) continue;
            if (writeMode == 1) { Plane[p][offset] = latch[p]; continue; }
            int data = writeMode switch
            {
                0 => (gc[1] >> p & 1) != 0 ? ((gc[0] >> p & 1) != 0 ? 0xFF : 0) : rotated,
                2 => (value >> p & 1) != 0 ? 0xFF : 0,
                _ => (gc[0] >> p & 1) != 0 ? 0xFF : 0,
            };
            if (writeMode != 3)
                data = func switch { 1 => data & latch[p], 2 => data | latch[p], 3 => data ^ latch[p], _ => data };
            Plane[p][offset] = (byte)(data & mask | latch[p] & ~mask);
        }
    }

    public void Out(int port, byte v)
    {
        switch (port)
        {
            case 0x3C0:
                if (!atrData) atrIndex = v & 31; else atr[atrIndex] = v;
                atrData = !atrData;
                break;
            case 0x3C4: seqIndex = v & 7; break;
            case 0x3C5: seq[seqIndex] = v; break;
            case 0x3C7: dacRead = v; dacPhase = 0; break;
            case 0x3C8: dacWrite = v; dacPhase = 0; break;
            case 0x3C9:
                rgb[dacPhase++] = (byte)((v & 63) * 255 / 63);
                if (dacPhase == 3)
                {
                    Dac[dacWrite] = 0xFF000000u | (uint)(rgb[0] << 16 | rgb[1] << 8 | rgb[2]);
                    dacWrite = (dacWrite + 1) & 255;
                    dacPhase = 0;
                }
                break;
            case 0x3CE: gcIndex = v & 15; break;
            case 0x3CF: gc[gcIndex] = v; break;
            case 0x3D4: crtcIndex = v & 31; break;
            case 0x3D5: crtc[crtcIndex] = v; break;
        }
    }

    public byte In(int port)
    {
        switch (port)
        {
            case 0x3C5: return seq[seqIndex];
            case 0x3CF: return gc[gcIndex];
            case 0x3D5: return crtc[crtcIndex];
            case 0x3C9:
                {
                    uint c = Dac[dacRead];
                    int v = (int)(c >> (16 - dacPhase * 8) & 255) * 63 / 255;
                    if (++dacPhase == 3) { dacPhase = 0; dacRead = (dacRead + 1) & 255; }
                    return (byte)v;
                }
            default: return 0;
        }
    }

    public void ResetAttributeFlipFlop() => atrData = false;

    /// <summary>Render the current 320x200 graphics frame as ARGB.</summary>
    public void Render(uint[] frame)
    {
        int start = crtc[0x0C] << 8 | crtc[0x0D];
        int pitch = crtc[0x13] * 2;
        for (int y = 0; y < 200; y++)
        {
            int line = start + y * pitch;
            for (int x = 0; x < 320; x++)
            {
                if (Mode == 0x13)
                {
                    int address = line + (x >> 2);
                    if ((seq[4] & 8) != 0) address <<= 2;
                    frame[y * 320 + x] = Dac[Plane[x & 3][address & 0xFFFF]];
                }
                else
                {
                    int address = (line + (x >> 3)) & 0xFFFF, bit = 7 - (x & 7), colour = 0;
                    for (int p = 0; p < 4; p++) colour |= (Plane[p][address] >> bit & 1) << p;
                    frame[y * 320 + x] = Dac[atr[colour] & 63];
                }
            }
        }
    }
}
