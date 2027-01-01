namespace Utopia.Sound;

/// <summary>An Amiga effect: a looped sample, its pitch and volume, and how many 50 Hz frames it lasts.</summary>
public sealed record AmigaEffect(sbyte[] Sample, int Period, int Volume, int Frames);

/// <summary>The music and effects on the user's own copy of the Amiga game disk.</summary>
public sealed class AmigaData
{
    // Disk offsets. Tunes are ProTracker modules, in the order the game numbers them (Music 1-4).
    private static readonly int[] TuneOffsets = { 0x95A00, 0xB3600, 0xC3000, 0x78600 };
    private const int EffectSamples = 0x6DC00, EffectTable = 0x29C90, BeepWave = 0x29CDE;

    // The game's memory addresses used by the effect table.
    private const int SamplesAddress = 0x2227A, BeepAddress = 0x14E0;

    public readonly byte[][] Tunes;
    public readonly List<AmigaEffect> Effects = new();

    private AmigaData(byte[] disk)
    {
        Tunes = TuneOffsets.Select(o => GameData.Unpack(disk.AsSpan(o).ToArray())).ToArray();
        foreach (var tune in Tunes)
            if (tune.Length < 1084 || System.Text.Encoding.ASCII.GetString(tune, 1080, 4) != "M.K.")
                throw new InvalidDataException("this is not the expected Utopia game disk");

        byte[] samples = GameData.Unpack(disk.AsSpan(EffectSamples).ToArray());
        int Word(int o) => disk[o] << 8 | disk[o + 1];
        for (int i = 0; i < 6; i++)
        {
            int at = EffectTable + i * 12;
            int address = Word(at) << 16 | Word(at + 2), length = Word(at + 4) * 2;
            byte[] source = address == BeepAddress ? disk : samples;
            int start = address == BeepAddress ? BeepWave : address - SamplesAddress;
            var sample = new sbyte[length];
            Buffer.BlockCopy(source, start, sample, 0, length);
            Effects.Add(new AmigaEffect(sample, Word(at + 6), Word(at + 8), Word(at + 10)));
        }
    }

    /// <summary>Load from "amiga whdload/Disk.1" under the given folder, or null if it is not there or not usable.</summary>
    public static AmigaData TryLoad(string root)
    {
        string path = Path.Combine(root, "amiga whdload", "Disk.1");
        if (!File.Exists(path)) return null;
        try { return new AmigaData(File.ReadAllBytes(path)); }
        catch (Exception e) when (e is InvalidDataException or ArgumentException or IndexOutOfRangeException)
        {
            Console.Error.WriteLine($"cannot read the Amiga sound: {e.Message}");
            return null;
        }
    }
}
