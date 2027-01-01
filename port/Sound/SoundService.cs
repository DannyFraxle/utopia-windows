namespace Utopia.Sound;

/// <summary>Stands where the DOS driver stood: takes the game's sound calls and runs the C# player.</summary>
public sealed class SoundService : IDisposable
{
    private readonly Machine m;
    private readonly GsSynth synth;
    private MusicPlayer player;
    private int timerCount;
    private bool timerOn;
    private ushort oldOffset, oldSegment;

    private readonly AmigaSound amiga;
    private readonly WaveOutput wave;
    private readonly List<byte[]> musicFiles;
    private bool useAmiga;

    /// <param name="root">The folder holding "pc dos" and "amiga whdload".</param>
    public SoundService(Machine machine, string root, bool preferAmiga, bool audible)
    {
        m = machine;
        var data = AmigaData.TryLoad(root);
        if (data != null) amiga = new AmigaSound(data, Path.Combine(AppContext.BaseDirectory, "amiga-effects.txt"));
        musicFiles = Enumerable.Range(1, 4)
            .Select(i => GameData.Unpack(File.ReadAllBytes(Path.Combine(root, "pc dos", $"music{i}.grd"))))
            .ToList();
        if (audible)
        {
            synth = new GsSynth(Path.Combine(AppContext.BaseDirectory, "gs-instruments.txt"));
            if (amiga != null) wave = new WaveOutput(amiga.Render);
        }
        UseAmiga = preferAmiga;
    }

    public string Description => UseAmiga ? "Amiga sound" : "GS sound";

    /// <summary>
    /// Off, as the game does it: the tune picked goes round and round. On: when it ends, the next of the
    /// three in-game tunes follows (Music 2, 3, 4).
    /// </summary>
    public bool Sequence
    {
        get => sequence;
        set { sequence = value; passes = Passes; }     // only ends from now on count
    }

    // A tune that follows on is read from here, memory the game does not use, not from the game's own copy.
    private const int OwnSegment = 0xE000;
    private byte[] ownSong;

    // The intro is the first program to install the sound driver. It asks for music1; the Amiga version's
    // intro tune is music4, so it gets that instead, with either sound set.
    private const int IntroAsks = 0, IntroTune = 3;
    private int programs;
    private bool sequence, playingTune;
    private int tuneIndex = -1, tuneHandle, passes;

    private int Passes => UseAmiga ? amiga.Passes : player?.Passes ?? 0;

    private byte Read(int address)
    {
        int at = (address & 0xFFFFF) - (OwnSegment << 4);
        return ownSong != null && (uint)at < ownSong.Length ? ownSong[at] : m.Ram[address & 0xFFFFF];
    }

    /// <summary>After a tick: moves on to the next tune if this one has just ended.</summary>
    private void FollowOn()
    {
        if (!playingTune || player.Fading != 0) return;
        int now = Passes;
        if (now == passes) return;
        passes = now;
        if (!sequence || now == 0) return;

        tuneIndex = tuneIndex is < 1 or >= 3 ? 1 : tuneIndex + 1;
        Console.Error.WriteLine($"on to music {tuneIndex + 1}");
        player.Stop(tuneHandle);
        ownSong = musicFiles[tuneIndex];
        player.Load(OwnSegment);
        tuneHandle = player.Play(0);
        amiga?.Load(tuneIndex);
        amiga?.Play(0);
        passes = Passes;
    }

    /// <summary>Reverberation on the Amiga tunes. GS has its own, from the synthesiser.</summary>
    public bool Reverb
    {
        get => amiga?.Reverb ?? false;
        set { if (amiga != null) amiga.Reverb = value; }
    }

    /// <summary>Which of the two sound sets is heard. Both follow the game, so this can change at any time.</summary>
    public bool UseAmiga
    {
        get => useAmiga;
        set
        {
            useAmiga = value && amiga != null;
            if (amiga != null) amiga.Muted = !useAmiga;
            if (synth != null) synth.Muted = useAmiga;
            passes = Passes;
        }
    }

    // The game loads one file at a time: one of the four tunes, or else the effects.
    private int MusicIndex(int segment)
        => musicFiles.FindIndex(f => m.Ram.AsSpan(segment << 4, Math.Min(f.Length, 0x2000)).SequenceEqual(f.AsSpan(0, Math.Min(f.Length, 0x2000))));

    /// <summary>The game has called the entry point of a Roland driver it just loaded.</summary>
    public void Install(int driverSegment, int interrupt)
    {
        StopTimer();                      // a new program: drop the previous one's timer
        playingTune = false;
        programs++;
        var image = new byte[0x15C0];
        Array.Copy(m.Ram, driverSegment << 4, image, 0, image.Length);
        player = new MusicPlayer(image, Read, b => synth?.Write(b));
        player.InstrumentsLoaded += list => synth?.SetInstruments(list);
        player.Install();
        Console.Error.WriteLine($"C# sound player installed on interrupt {interrupt:X2}");
        m.Write16(0, (ushort)(interrupt * 4), Machine.SoundCall);
        m.Write16(0, (ushort)(interrupt * 4 + 2), Machine.BiosSegment);
    }

    /// <summary>A software interrupt to the sound service; AX selects the function.</summary>
    public void Call()
    {
        var cpu = m.Cpu;
        var r = cpu.R;
        switch (r[Cpu.AX])
        {
            case 0: playingTune = false; StopTimer(); player.SetVolume(0); player.Initialise(); amiga?.Stop(); break;
            case 1: playingTune = false; player.Initialise(); amiga?.Stop(); cpu.CF = false; break;
            case 2: player.Tick(); FollowOn(); break;
            case 3: StartTimer(); if (amiga != null) amiga.Paused = false; break;
            case 4: StopTimer(); if (amiga != null) amiga.Paused = true; break;
            case 5:
                Console.Error.WriteLine($"play sound {r[Cpu.CX]}");
                r[Cpu.DI] = (ushort)player.Play(r[Cpu.CX]);
                amiga?.Play(r[Cpu.CX]);
                if (tuneIndex >= 0)
                {
                    playingTune = true;
                    tuneHandle = r[Cpu.DI];
                    passes = Passes;
                }
                break;
            case 6: playingTune = false; player.Stop(r[Cpu.DI]); amiga?.Stop(); break;
            case 7: player.FadeOut(cpu.R8(1)); amiga?.FadeOut(cpu.R8(1)); break;
            case 8: cpu.SetR8(0, player.Fading); break;
            case 10: player.SetVolume(cpu.R8(1)); break;
            case 12:
                {
                    int index = MusicIndex(r[Cpu.DX]);
                    Console.Error.WriteLine(index < 0 ? "the game loaded the effects" : $"the game loaded music {index + 1}");
                    ownSong = null;
                    playingTune = false;
                    int segment = r[Cpu.DX];
                    if (programs == 1 && index == IntroAsks)
                    {
                        Console.Error.WriteLine($"the intro gets music {IntroTune + 1}");
                        index = IntroTune;
                        ownSong = musicFiles[index];
                        segment = OwnSegment;
                    }
                    tuneIndex = index;
                    player.Load(segment);
                    amiga?.Load(index);
                }
                break;
            case 13: player.Bend(r[Cpu.DI], (short)r[Cpu.DX]); break;
        }
    }

    private void StartTimer()
    {
        if (timerOn) return;
        timerOn = true;
        oldOffset = m.Read16(0, 0x20);
        oldSegment = m.Read16(0, 0x22);
        m.Write16(0, 0x20, Machine.SoundTimer);
        m.Write16(0, 0x22, Machine.BiosSegment);
        m.SetTimerDivisor(0x5D37);           // 50 Hz
        timerCount = 3;
    }

    private void StopTimer()
    {
        if (!timerOn) return;
        timerOn = false;
        m.Write16(0, 0x20, oldOffset);
        m.Write16(0, 0x22, oldSegment);
        m.SetTimerDivisor(65536);
    }

    /// <summary>Timer interrupt. Returns the previous handler when it is that handler's turn too.</summary>
    public (ushort Segment, ushort Offset)? Timer()
    {
        player.Tick();
        FollowOn();
        if (--timerCount > 0) return null;
        timerCount = 3;
        return (oldSegment, oldOffset);
    }

    public void Dispose()
    {
        wave?.Dispose();
        synth?.Dispose();
    }
}
