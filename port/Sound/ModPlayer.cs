namespace Utopia.Sound;

/// <summary>Plays a 31-instrument, 4-channel ProTracker module the way the Amiga's sound chip would.</summary>
public sealed class ModPlayer
{
    public const double PaulaClock = 3_546_895;        // PAL: sample rate = clock / period

    private sealed record Sample(sbyte[] Data, int Finetune, int Volume, int LoopStart, int LoopLength);

    private sealed class Channel
    {
        public Sample Instrument, Playing;
        public double Position;
        public int Period, Volume, Target, PortaSpeed, Offset;
        public int VibratoPosition, VibratoSpeed, VibratoDepth, TremoloPosition, TremoloSpeed, TremoloDepth;
        public int Effect, Parameter, Note, LoopRow, LoopCount;
        public int PeriodOffset, VolumeOffset;
    }

    private static readonly int[] Sine =
    {
        0, 24, 49, 74, 97, 120, 141, 161, 180, 197, 212, 224, 235, 244, 250, 253,
        255, 253, 250, 244, 235, 224, 212, 197, 180, 161, 141, 120, 97, 74, 49, 24,
    };

    private readonly Sample[] samples = new Sample[31];
    private readonly byte[] orders, patterns;
    private readonly int length;
    private readonly Channel[] channels = { new(), new(), new(), new() };
    private readonly int sampleRate;
    private int order, row, tick, speed = 6, tempo = 125, patternDelay;
    private int jumpOrder = -1, jumpRow = -1;
    private double samplesToTick;

    public ModPlayer(byte[] module, int outputRate)
    {
        sampleRate = outputRate;
        int Word(int o) => (module[o] << 8 | module[o + 1]) * 2;
        length = module[950];
        orders = module.AsSpan(952, 128).ToArray();
        int patternCount = orders.Max() + 1;
        patterns = module.AsSpan(1084, patternCount * 1024).ToArray();
        int at = 1084 + patterns.Length;
        for (int i = 0; i < 31; i++)
        {
            int header = 20 + i * 30, size = Word(header + 22);
            var data = new sbyte[Math.Min(size, Math.Max(0, module.Length - at))];
            Buffer.BlockCopy(module, at, data, 0, data.Length);
            at += size;
            int loopStart = Word(header + 26), loopLength = Word(header + 28);
            if (loopStart + loopLength > data.Length) loopLength = Math.Max(0, data.Length - loopStart);
            samples[i] = new Sample(data, module[header + 24] & 15, Math.Min(64, (int)module[header + 25]), loopStart, loopLength > 2 ? loopLength : 0);
        }
    }

    /// <summary>Add this tune to a stereo buffer (left, right, left, right ...).</summary>
    public void Mix(float[] buffer, float gain)
    {
        for (int i = 0; i < buffer.Length; i += 2)
        {
            if (samplesToTick <= 0) { Tick(); samplesToTick += sampleRate * 2.5 / tempo; }
            samplesToTick--;
            float left = 0, right = 0;
            for (int c = 0; c < 4; c++)
            {
                float value = Next(channels[c]);
                // the Amiga puts channels 0 and 3 on the left, 1 and 2 on the right; soften that a little
                bool isLeft = c is 0 or 3;
                left += value * (isLeft ? 0.8f : 0.2f);
                right += value * (isLeft ? 0.2f : 0.8f);
            }
            buffer[i] += left * gain * 0.5f;
            buffer[i + 1] += right * gain * 0.5f;
        }
    }

    private float Next(Channel c)
    {
        var s = c.Playing;
        int period = c.Period + c.PeriodOffset;
        if (s == null || s.Data.Length == 0 || period <= 0) return 0;
        int index = (int)c.Position;
        if (s.LoopLength > 0)
        {
            int end = s.LoopStart + s.LoopLength;
            if (index >= end) { c.Position = s.LoopStart + (c.Position - end) % s.LoopLength; index = (int)c.Position; }
        }
        if (index >= s.Data.Length) return 0;
        float value = s.Data[index];
        int after = index + 1;
        if (s.LoopLength > 0 && after >= s.LoopStart + s.LoopLength) after = s.LoopStart;
        if (after < s.Data.Length) value += (s.Data[after] - value) * (float)(c.Position - index);
        c.Position += PaulaClock / Math.Max(period, 113) / sampleRate;
        return value / 128f * Math.Clamp(c.Volume + c.VolumeOffset, 0, 64) / 64f;
    }

    /// <summary>How many times the tune has come to its end and started again.</summary>
    public int Passes { get; private set; }

    // ---- sequencing ----
    private void Tick()
    {
        if (tick == 0 && patternDelay == 0) ReadRow();
        else foreach (var c in channels) Continue(c);

        if (++tick < speed) return;
        tick = 0;
        if (patternDelay > 0 && --patternDelay > 0) return;
        row++;
        if (jumpOrder >= 0 || jumpRow >= 0)
        {
            if (jumpOrder >= 0 && jumpOrder <= order) Passes++;
            order = jumpOrder >= 0 ? jumpOrder : order + 1;
            row = Math.Max(jumpRow, 0);
            jumpOrder = jumpRow = -1;
        }
        else if (row >= 64) { row = 0; order++; }
        if (order >= length) { order = 0; Passes++; }
    }

    private static int Tuned(int period, int finetune)
        => (int)Math.Round(period * Math.Pow(2, -((finetune ^ 8) - 8) / 96.0));

    private void ReadRow()
    {
        int pattern = orders[order];
        for (int i = 0; i < 4; i++)
        {
            var c = channels[i];
            int at = pattern * 1024 + row * 16 + i * 4;
            int instrument = (patterns[at] & 0xF0) | patterns[at + 2] >> 4;
            int note = (patterns[at] & 0x0F) << 8 | patterns[at + 1];
            c.Effect = patterns[at + 2] & 0x0F;
            c.Parameter = patterns[at + 3];
            c.PeriodOffset = c.VolumeOffset = 0;

            if (instrument is > 0 and <= 31)
            {
                c.Instrument = samples[instrument - 1];
                c.Volume = c.Instrument.Volume;
            }
            if (c.Effect == 9 && c.Parameter != 0) c.Offset = c.Parameter * 256;
            if (note != 0 && c.Instrument != null)
            {
                c.Note = Tuned(note, c.Instrument.Finetune);
                if (c.Effect is 3 or 5) c.Target = c.Note;
                else if (!(c.Effect == 0xE && c.Parameter >> 4 == 0xD)) Start(c);
            }
            RowEffect(c);
        }
    }

    private void Start(Channel c)
    {
        c.Playing = c.Instrument;
        c.Period = c.Note;
        c.Position = c.Effect == 9 ? c.Offset : 0;
        c.VibratoPosition = c.TremoloPosition = 0;
    }

    private void RowEffect(Channel c)
    {
        int p = c.Parameter, x = p >> 4, y = p & 15;
        switch (c.Effect)
        {
            case 3: if (p != 0) c.PortaSpeed = p; break;
            case 4: if (x != 0) c.VibratoSpeed = x; if (y != 0) c.VibratoDepth = y; break;
            case 7: if (x != 0) c.TremoloSpeed = x; if (y != 0) c.TremoloDepth = y; break;
            case 0xB: jumpOrder = p; break;
            case 0xC: c.Volume = Math.Min(64, p); break;
            case 0xD: jumpRow = Math.Min(63, x * 10 + y); break;
            case 0xF:
                if (p == 0) break;
                if (p < 32) speed = p; else tempo = p;
                break;
            case 0xE:
                switch (x)
                {
                    case 1: c.Period = Math.Max(113, c.Period - y); break;
                    case 2: c.Period = Math.Min(856, c.Period + y); break;
                    case 6:
                        if (y == 0) c.LoopRow = row;
                        else if (c.LoopCount == 0) { c.LoopCount = y; jumpRow = c.LoopRow; jumpOrder = order; }
                        else if (--c.LoopCount > 0) { jumpRow = c.LoopRow; jumpOrder = order; }
                        break;
                    case 0xA: c.Volume = Math.Min(64, c.Volume + y); break;
                    case 0xB: c.Volume = Math.Max(0, c.Volume - y); break;
                    case 0xE: patternDelay = y + 1; break;
                }
                break;
        }
    }

    private void Continue(Channel c)
    {
        int p = c.Parameter, x = p >> 4, y = p & 15;
        switch (c.Effect)
        {
            case 0:
                if (p != 0)
                {
                    int semitones = (tick % 3) switch { 1 => x, 2 => y, _ => 0 };
                    c.PeriodOffset = (int)(c.Period * Math.Pow(2, -semitones / 12.0)) - c.Period;
                }
                break;
            case 1: c.Period = Math.Max(113, c.Period - p); break;
            case 2: c.Period = Math.Min(856, c.Period + p); break;
            case 3: Slide(c); break;
            case 4: Vibrato(c); break;
            case 5: Slide(c); VolumeSlide(c); break;
            case 6: Vibrato(c); VolumeSlide(c); break;
            case 7:
                c.VolumeOffset = Wave(c.TremoloPosition) * c.TremoloDepth / 64;
                c.TremoloPosition = (c.TremoloPosition + c.TremoloSpeed) & 63;
                break;
            case 0xA: VolumeSlide(c); break;
            case 0xE:
                if (x == 9 && y != 0 && tick % y == 0) c.Position = 0;
                else if (x == 0xC && tick == y) c.Volume = 0;
                else if (x == 0xD && tick == y && c.Note != 0) Start(c);
                break;
        }
    }

    private static int Wave(int position) => position < 32 ? Sine[position] : -Sine[position - 32];

    private static void Vibrato(Channel c)
    {
        c.PeriodOffset = Wave(c.VibratoPosition) * c.VibratoDepth / 128;
        c.VibratoPosition = (c.VibratoPosition + c.VibratoSpeed) & 63;
    }

    private static void Slide(Channel c)
    {
        if (c.Target == 0) return;
        if (c.Period < c.Target) c.Period = Math.Min(c.Target, c.Period + c.PortaSpeed);
        else c.Period = Math.Max(c.Target, c.Period - c.PortaSpeed);
    }

    private static void VolumeSlide(Channel c)
    {
        int x = c.Parameter >> 4, y = c.Parameter & 15;
        c.Volume = Math.Clamp(c.Volume + (x != 0 ? x : -y), 0, 64);
    }
}
