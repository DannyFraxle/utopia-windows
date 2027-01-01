namespace Utopia.Sound;

/// <summary>
/// C# replacement for the game's Roland driver (mt32.drv): the same song format, effects and MIDI output.
/// The driver's tables and message templates are taken from the user's own copy of the file at run time.
/// Comments give the address of the routine each method replaces.
/// </summary>
public sealed class MusicPlayer
{
    private const int Voices = 8, VoiceSize = 0x16, ChannelSize = 32;
    private const int Channels = 0x13E7, VoiceTable = 0x14E7, FreeList = 0x15A7;

    private readonly byte[] d;                          // driver image: tables and state, at the original offsets
    private readonly Func<int, byte> memory;            // reads the song data by linear address
    private readonly Action<byte> output;               // MIDI bytes
    private readonly byte[] channelVolume = new byte[16];
    private int songSegment, patternTable, lastStatus = -1, currentVoice;

    /// <summary>Raised after a song is loaded, with the Roland patch and name of each instrument.</summary>
    public event Action<IReadOnlyList<Instrument>> InstrumentsLoaded;
    public readonly record struct Instrument(int Program, int Group, int Number, int KeyShift, int BendRange, string Name);

    public MusicPlayer(byte[] driverImage, Func<int, byte> readMemory, Action<byte> midiOutput)
    {
        d = (byte[])driverImage.Clone();
        memory = readMemory;
        output = midiOutput;
    }

    private int Word(int o) => d[o] | d[o + 1] << 8;
    private void SetWord(int o, int v) { d[o] = (byte)v; d[o + 1] = (byte)(v >> 8); }

    private void Send(int value)                                                 // 0d7e
    {
        byte b = (byte)value;
        if ((b & 0x80) != 0)
        {
            if (b == lastStatus) return;
            lastStatus = b;
        }
        output(b);
    }

    private void Send(int a, int b) { Send(a); Send(b); }
    private void Send(int a, int b, int c) { Send(a); Send(b); Send(c); }

    private void Exclusive(int at)                                               // 0d39
    {
        int count = d[at++];
        while (count-- > 0) Send(d[at++]);
        count = d[at++];
        int sum = 0;
        while (count-- > 0) { sum += d[at]; Send(d[at++]); }
        Send(-sum & 0x7F);
        Send(0xF7);
    }

    /// <summary>How many times a tune has reached its end (and gone round again, if it is one that does).</summary>
    public int Passes { get; private set; }

    // ---- setup ----
    public void Install() { Detect(); d[0x107D] = 0xFF; }                        // 00de

    private void Detect()                                                        // 0c9f
    {
        Exclusive(0xEB0);
        for (int i = 1; i < 10; i++)
        {
            Send(0xB0 + i, 0x7B, 0);
            Send(0xB0 + i, 0x40, 0);
            Send(0xE0 + i, 0, 0x40);
        }
        Exclusive(0xE0B);
    }

    public void Initialise() { Detect(); Reset(); }                              // 01f5

    private void MasterVolume() { d[0xEAF] = d[0x1074]; Exclusive(0xEA5); }      // 0576

    private void Reset()                                                         // 0590
    {
        MasterVolume();
        Array.Clear(d, VoiceTable, Voices * VoiceSize);
        for (int i = 0; i < 8; i++) d[FreeList + i] = (byte)i;
        Array.Copy(d, 0xEBB + 7 * 8, d, 0xE9C, 8);
        Exclusive(0xE92);
        for (int channel = 1; channel <= 8; channel++) ResetChannel(channel);
    }

    private void ResetChannel(int c)                                             // 05dd
    {
        Send(0xB0 + c, 0x7B, 0);
        Send(0xB0 + c, 0x79, 0);
        Send(0xB0 + c, 0x07, 0x7F);
        Send(0xB0 + c, 0x0A, 0x40);
    }

    /// <summary>Load an unpacked .grd file found at segment:0.</summary>
    public void Load(int segment)                                                // 0222
    {
        int at = segment << 4;
        void Copy(int to, int count) { for (int i = 0; i < count; i++) d[to + i] = memory(at++); }

        songSegment = segment;
        Copy(0xEFC, 0xD8);
        patternTable = 0x918;
        if (Word(0xEFC) >= 0x9AB6) { Copy(0xEFC + 0xD8, 0x40); patternTable = 0x958; }
        Copy(0x1014, 0x40);
        at += 0x800;                       // the sound table stays in the song data
        Copy(0x107E, 0x200);

        int last = 0;                                                            // 0622
        for (int i = 0; i < 0x7F; i++) last = Math.Max(last, d[0xF14 + i]);
        int instruments = ((songSegment + Word(0x107E + ((last + 1) & 0xFF) * 2)) << 4) + patternTable;
        Upload(instruments);
        Reset();
    }

    private void Upload(int at)                                                  // 0646
    {
        var loaded = new List<Instrument>();
        for (int i = 0; i < 0x40; i++)
        {
            if (d[0xF94 + i * 2] == 0) continue;
            UploadOne(i, at, loaded);
            at += 0x100;
        }
        for (int i = 0; i < 0x40; i++) Send(0xC1, i);
        InstrumentsLoaded?.Invoke(loaded);
    }

    private void UploadOne(int i, int at, List<Instrument> loaded)               // 0693
    {
        if (memory(at) == 0x20) return;

        int address = i * 8;
        d[0xE7B] = (byte)(address >> 7);
        d[0xE7C] = (byte)(address & 0x7F);
        for (int k = 0; k < 8; k++) d[0xE7D + k] = memory(at + k);
        var name = new char[10];
        for (int k = 0; k < 10; k++) name[k] = (char)memory(at + 8 + k);
        loaded.Add(new Instrument(i, d[0xE7D], d[0xE7E], d[0xE7F], d[0xE81], new string(name).TrimEnd('\0', ' ')));
        if (d[0xE7D] != 3) d[0xE7E] = (byte)i;
        Exclusive(0xE73);
        at += 8 + 0xA;

        int low = 0x0A, high = (i * 2) & 0xFF;
        d[0xE6D] = (byte)high;
        d[0xE6E] = (byte)low;
        for (int k = 0; k < 4; k++) d[0xE6F + k] = memory(at++);
        Exclusive(0xE65);
        void Advance(int n)
        {
            low = (low + n) & 0xFF;
            if (low > 0x7F) { low &= 0x7F; high++; }
        }
        Advance(4);

        for (int partial = 0; partial < 4; partial++)
        {
            d[0xE29] = (byte)high;
            d[0xE2A] = (byte)low;
            for (int k = 0; k < 0x3A; k++) d[0xE2B + k] = memory(at++);
            Exclusive(0xE21);
            Advance(0x3A);
        }
    }

    // ---- calls made by the game ----

    /// <summary>Start a tune or effect from the sound table. Returns its handle.</summary>
    public int Play(int sound)                                                   // 0293
    {
        Array.Clear(channelVolume);
        int entry = (songSegment << 4) + patternTable - 0x800 + ((sound << 4) & 0xFFFF);
        int wanted = memory(entry + 13);
        int voice = Allocate(wanted);
        if (voice < 0) return lastHandle;
        lastHandle = voice;
        d[voice + 1] = (byte)wanted;
        d[voice + 2] = 6;
        d[voice + 3] = d[voice + 0xA] = memory(entry + 10);
        SetWord(voice + 4, patternTable);
        d[voice + 6] = d[voice + 7] = d[voice + 8] = d[voice + 0xC] = 0;
        d[voice + 9] = memory(entry + 12);
        d[voice + 0xB] = (byte)(memory(entry + 11) + 1);
        for (int c = 0; c < 8; c++) d[Channels + c * ChannelSize + 0xB] = 0xFF;
        d[voice] = 0xFF;
        return voice;
    }
    private int lastHandle;

    private int Allocate(int wanted)                                             // 034f
    {
        for (int voice = VoiceTable; voice < VoiceTable + Voices * VoiceSize; voice += VoiceSize)
        {
            if (d[voice] != 0) continue;
            var free = d.AsSpan(FreeList, 8).ToArray();
            int to = voice + 0xD, remaining = wanted;
            for (int i = 0; i < 8; i++)
            {
                byte channel = d[FreeList + i];
                if (channel == 0xFF) continue;
                d[FreeList + i] = 0xFF;
                d[to++] = channel;
                ResetChannel(channel + 1);
                if (--remaining == 0) return voice;
            }
            free.CopyTo(d, FreeList);
            return -1;
        }
        return -1;
    }

    public void Stop(int voice)                                                  // 03c5
    {
        if (voice < VoiceTable || voice >= VoiceTable + Voices * VoiceSize) return;
        d[voice] = 0;
        int count = d[voice + 1];
        for (int i = 0; i < count; i++)
        {
            byte channel = d[voice + 0xD + i];
            d[FreeList + channel] = channel;
            ResetChannel(channel + 1);
        }
    }

    public void FadeOut(int step)                                                // 048d
    {
        if (d[0x107D] != 0xFF || d[0x1074] == 0) return;
        d[0x1076] = (byte)step;
        d[0x107A] = 0xFF;
    }

    public byte Fading => d[0x107A];                                             // 03f4

    public void SetVolume(int volume)                                            // 01b9
    {
        if (volume == d[0x1074]) return;
        d[0x1074] = (byte)Math.Min(volume, 0x64);
        MasterVolume();
    }

    public void Bend(int voice, short amount)                                    // 042b
    {
        if (voice < VoiceTable || voice >= VoiceTable + Voices * VoiceSize) return;
        int channel = d[voice + 0xD];
        int s = Channels + channel * ChannelSize;
        int bend = Word(s + 8);
        if (amount < 0) bend = Math.Max(0, bend - ((-amount << 5) & 0xFFFF));
        else bend = Math.Min(0x3FFF, (bend + ((amount << 5) & 0xFFFF)) & 0xFFFF);
        SetWord(s + 8, bend);
        SendBend(s, channel + 1);
    }

    // ---- the 50 Hz tick ----
    public void Tick()                                                           // 078c
    {
        d[0x107C]++;
        Fade();
        for (int voice = VoiceTable; voice < VoiceTable + Voices * VoiceSize; voice += VoiceSize)
            if (d[voice] != 0) { currentVoice = voice; TickVoice(voice); }
    }

    private void Fade()                                                          // 054a
    {
        if (d[0x107A] == 0 || --d[0x1078] != 0) return;
        d[0x1078] = 2;
        int volume = d[0x1074] - d[0x1076];
        d[0x1074] = (byte)Math.Max(volume, 0);
        MasterVolume();
        if (volume < 0) d[0x107A] = 0;
    }

    private void TickVoice(int voice)                                            // 07b5
    {
        int count = d[voice + 1];
        if (++d[voice + 6] < d[voice + 2])
        {
            for (int i = 0; i < count; i++) ForChannel(d[voice + 0xD + i], TickEffect);
        }
        else
        {
            d[voice + 6] = 0;
            ReadRow(voice);
            for (int i = 0; i < count; i++) ForChannel(d[voice + 0xD + i], Trigger);
            if (d[voice + 8] == 0x40) NextPattern(voice);
        }
        if (d[voice + 7] != 0) NextPattern(voice);
    }

    private void ForChannel(int channel, Action<int, int> action) => action(Channels + channel * ChannelSize, channel + 1);

    private void NextPattern(int voice)                                          // 0842
    {
        d[voice + 6] = d[voice + 7] = d[voice + 8] = 0;
        SetWord(voice + 4, patternTable);
        if (++d[voice + 3] != d[voice + 0xB]) return;
        d[voice + 0xC] = 0xFF;
        Passes++;
        if (d[voice + 9] == 0) Stop(voice);
        else d[voice + 3] = d[voice + 0xA];
    }

    private void ReadRow(int voice)                                              // 0882
    {
        d[voice + 8]++;
        int row = Word(voice + 4);
        int segment = (songSegment + Word(0x107E + d[0xF14 + d[voice + 3]] * 2)) & 0xFFFF;
        byte Read(int o) => memory((segment << 4) + (o & 0xFFFF));

        int flags = Read(row) | Read(row + 1) << 8;
        int at = row + 2;
        for (int i = 0; i < d[voice + 1]; i++)
        {
            int s = Channels + (d[voice + 0xD + i] & 7) * ChannelSize;
            int type = flags >> (14 - 2 * i) & 3;
            switch (type)
            {
                case 0: Array.Clear(d, s, 7); break;
                case 1: Array.Clear(d, s, 5); d[s + 5] = Read(at++); d[s + 6] = Read(at++); break;
                case 2: Array.Clear(d, s, 7); d[s] = Read(at++); d[s + 4] = Read(at++); break;
                default: for (int k = 0; k < 7; k++) d[s + k] = Read(at++); break;
            }
        }

        // The row's length covers every channel in the song, not only this voice's.
        int length = 0;
        for (int i = 0; i < d[0x1014]; i++) length += d[0x13DE + (flags >> (14 - 2 * i) & 3)];
        SetWord(voice + 4, row + 2 + (length & 0xFF));
    }

    private bool HasNotes(int s) => (d[s] | d[s + 1] | d[s + 2] | d[s + 3]) != 0;

    private void Trigger(int s, int c)                                           // 0935
    {
        int instrument = d[s + 4];
        if (instrument != 0)
        {
            if (HasNotes(s))
            {
                int volume = (d[0xF95 + (instrument - 1) * 2] << 1) & 0xFF;
                if (volume >= 0x80) volume = 0x7F;
                if (d[s + 5] == 0xC)
                {
                    volume = (d[s + 6] << 1) & 0xFF;
                    if (volume >= 0x80) volume = 0x7F;
                    d[s + 5] = d[s + 6] = 0;
                }
                if (volume != channelVolume[c])
                {
                    channelVolume[c] = (byte)volume;
                    Send(0xB0 + c, 7, volume);
                }
            }
            if (instrument - 1 != d[s + 0xB])
            {
                d[s + 0xB] = (byte)(instrument - 1);
                Send(0xC0 + c, instrument - 1);
            }
        }

        if (!HasNotes(s)) { RowEffect(s, c); return; }
        if (d[s + 5] == 3) { StartPortamento(s); RowEffect(s, c); return; }
        RowEffect(s, c);
        NoteOn(s, c, d[s]);
        for (int i = 1; i <= 3; i++)
            if (d[s + i] != 0) Send(0x90 + c, d[s + i], 0x7F);
    }

    private void NoteOn(int s, int c, int note)                                  // 0b61
    {
        if (note == 0) return;
        if (Word(s + 8) != 0x2000) { SetWord(s + 8, 0x2000); SendBend(s, c); }
        Send(0xB0 + c, 0x7B, 0);
        Send(0x90 + c);
        d[s + 0xA] = (byte)note;
        Send(note, 0x7F);
    }

    private void SendBend(int s, int c)                                          // 0a79
    {
        int bend = Word(s + 8);
        Send(0xE0 + c, bend & 0x7F, (bend >> 7) & 0x7F);
    }

    private void SendVolumeIfChanged(int c, int volume)                          // 0a2c
    {
        if (volume == channelVolume[c]) return;
        channelVolume[c] = (byte)volume;
        int scaled = (volume << 1) & 0xFF;
        Send(0xB0 + c, 7, scaled >= 0x80 ? 0x7F : scaled);
    }

    private int Period(int note) => Word(0x1286 + note * 2);

    private void StartPortamento(int s)                                          // 0bb2
    {
        d[s + 0x12] = d[s];
        int target = Period(d[s]), now = Period(d[s + 0xA]);
        SetWord(s + 0xC, target);
        SetWord(s + 0x10, now);
        d[s + 0xE] = 0;
        if (target == now) SetWord(s + 0xC, 0);
        else if (target < now) d[s + 0xE] = 1;
    }

    private void RowEffect(int s, int c)                                         // 09fe, table at 139e
    {
        int p = d[s + 6], v = currentVoice;
        switch (d[s + 5] & 0x1F)
        {
            case 4: Send(0xB0 + c, 1, (d[s + 3] & 0xF) << 3); break;
            case 5:                                                              // pan
                {
                    int pan = 0x40;
                    if ((p & 0xF0) != 0) pan = ((p & 0xF0) >> 2) + 0x40;
                    else if ((p & 0x0F) != 0) pan = (-(((p & 0xF) << 2) - 0x40)) & 0xFF;
                    else d[s + 5] = 0;
                    Send(0xB0 + c, 0x0A, pan);
                }
                break;
            case 6: d[s + 5] = 0; Send(0xB0 + c, 0x7B, 0); break;
            case 7: d[s + 5] = 0; d[0xE8F] = (byte)p; Exclusive(0xE85); break;    // reverb mode
            case 8:
                d[s + 5] = 0;
                d[0xE90] = (byte)(p & 0xF);
                d[0xE91] = (byte)(p >> 4);
                Exclusive(0xE85);
                break;
            case 11: d[v + 3] = (byte)(p - 1); d[v + 7] ^= 0xFF; break;           // jump
            case 12:                                                             // set volume
                if (d[s + 6] >= 0x40) d[s + 6] = 0x40;
                d[s + 7] = d[s + 6];
                SendVolumeIfChanged(c, d[s + 7]);
                break;
            case 13: d[v + 7] ^= 0xFF; break;                                    // pattern break
            case 14: d[v + 0xC] = 0xFF; break;
            case 15:                                                             // speed
                if ((p & 0x1F) != 0) { d[v + 6] = 0; d[v + 2] = (byte)(p & 0x1F); }
                break;
        }
    }

    private void TickEffect(int s, int c)                                        // 09e7, table at 135e
    {
        if ((d[s + 5] | d[s + 6]) == 0) return;
        int p = d[s + 6];
        switch (d[s + 5] & 0x1F)
        {
            case 1: SetWord(s + 8, Word(s + 8) + (p << 5)); SendBend(s, c); break;
            case 2: SetWord(s + 8, Word(s + 8) - (p << 5)); SendBend(s, c); break;
            case 3: Portamento(s, c); break;
            case 10:                                                             // volume slide
                if (p >> 4 != 0)
                {
                    d[s + 7] = (byte)(d[s + 7] + (p >> 4));
                    if (d[s + 7] >= 0x40) d[s + 7] = 0x40;
                }
                else d[s + 7] = (byte)Math.Max(0, d[s + 7] - (p & 0xF));
                SendVolumeIfChanged(c, d[s + 7]);
                break;
        }
    }

    private void Portamento(int s, int c)                                        // 0bea
    {
        if (d[s + 6] != 0) { d[s + 0xF] = d[s + 6]; d[s + 6] = 0; }
        if (Word(s + 0xC) == 0) return;
        int speed = d[s + 0xF];
        bool arrived;
        if (d[s + 0xE] == 0)
        {
            SetWord(s + 0x10, Word(s + 0x10) + speed);
            SetWord(s + 8, Word(s + 8) - (speed << 5));
            arrived = Word(s + 0x10) >= Word(s + 0xC);
        }
        else
        {
            bool borrow = Word(s + 0x10) < speed;
            SetWord(s + 0x10, Word(s + 0x10) - speed);
            if (!borrow) SetWord(s + 8, Word(s + 8) + (speed << 5));
            arrived = borrow || Word(s + 0x10) <= Word(s + 0xC);
        }
        if (arrived) { SetWord(s + 0xC, 0); NoteOn(s, c, d[s + 0x12]); }
        else SendBend(s, c);
    }
}
