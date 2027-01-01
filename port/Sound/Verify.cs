namespace Utopia.Sound;

/// <summary>
/// Runs the original mt32.drv on the emulator and the C# player side by side with the same calls,
/// and compares their MIDI output byte for byte.
/// </summary>
internal static class Verify
{
    private const int Stub = 0x1000, Driver = 0x2000, Song = 0x3000, Vector = 0x65;

    public static int Run(string game, string save)
    {
        int failures = 0;
        byte[] driver = File.ReadAllBytes(Path.Combine(game, "mt32.drv"));
        foreach (string file in Directory.GetFiles(game, "*.grd").Order())
        {
            byte[] song = GameData.Unpack(File.ReadAllBytes(file));
            int table = (song[0] | song[1] << 8) >= 0x9AB6 ? 0x958 : 0x918;
            bool effects = Path.GetFileName(file).StartsWith("fx", StringComparison.OrdinalIgnoreCase);
            var sounds = Enumerable.Range(0, 128).Where(n => song[table - 0x800 + n * 16 + 13] != 0).ToList();
            foreach (int sound in sounds)
            {
                int ticks = effects ? 2000 : 40_000;      // 40 000 ticks is over 13 minutes of music
                var original = Original(driver, song, sound, ticks);
                var port = Port(driver, song, sound, ticks);
                int same = 0;
                while (same < original.Count && same < port.Count && original[same] == port[same]) same++;
                bool ok = same == original.Count && same == port.Count;
                if (!ok) failures++;
                Console.WriteLine($"{Path.GetFileName(file),-11} sound {sound}: original {original.Count} bytes, C# {port.Count}: "
                                  + (ok ? "identical" : $"DIFFER at byte {same}"));
            }
        }
        return failures == 0 ? 0 : 1;
    }

    private static List<byte> Original(byte[] driver, byte[] song, int sound, int ticks)
    {
        var m = new Machine(".", ".");
        Array.Copy(driver, 0, m.Ram, Driver << 4, driver.Length);
        Array.Copy(song, 0, m.Ram, Song << 4, song.Length);
        var cpu = m.Cpu;
        cpu.S[Cpu.SS] = Stub;
        cpu.R[Cpu.SP] = 0xFF00;

        void Finish()
        {
            for (long i = 0; cpu.S[Cpu.CS] != Stub; i++)
            {
                if (i > 50_000_000) throw new InvalidOperationException("the original driver did not return");
                cpu.Step();
            }
        }
        void Call(int function)
        {
            cpu.S[Cpu.CS] = Stub; cpu.IP = 0;
            cpu.R[Cpu.AX] = (ushort)function;
            cpu.Interrupt(Vector);
            Finish();
        }

        cpu.R[Cpu.AX] = Vector;
        cpu.Push(Stub); cpu.Push(0);
        cpu.S[Cpu.CS] = Driver; cpu.IP = 0;
        Finish();
        Call(1);
        cpu.R[Cpu.DX] = Song; cpu.R[Cpu.SI] = 0;
        Call(12);
        cpu.R[Cpu.CX] = (ushort)sound;
        Call(5);
        ushort handle = cpu.R[Cpu.DI];
        for (int t = 0; t < ticks; t++)
        {
            if (t == ticks - 400) { cpu.R[Cpu.CX] = 3; Call(7); }      // also exercise the fade
            if (t == 100) { cpu.R[Cpu.CX] = 0x32; Call(10); }            // volume (in CL)
            if (t is 200 or 300) { cpu.R[Cpu.DI] = handle; cpu.R[Cpu.DX] = (ushort)(t == 200 ? 40 : -90); Call(13); }
            Call(2);
        }
        cpu.R[Cpu.DI] = handle;
        Call(6);
        return m.MidiLog;
    }

    private static List<byte> Port(byte[] driver, byte[] song, int sound, int ticks)
    {
        var ram = new byte[0x100000];
        Array.Copy(song, 0, ram, Song << 4, song.Length);
        var bytes = new List<byte>();
        var player = new MusicPlayer(driver, a => ram[a & 0xFFFFF], bytes.Add);
        player.Install();
        player.Initialise();
        player.Load(Song);
        int handle = player.Play(sound);
        for (int t = 0; t < ticks; t++)
        {
            if (t == ticks - 400) player.FadeOut(3);
            if (t == 100) player.SetVolume(0x32);
            if (t is 200 or 300) player.Bend(handle, (short)(t == 200 ? 40 : -90));
            player.Tick();
        }
        player.Stop(handle);
        return bytes;
    }
}
