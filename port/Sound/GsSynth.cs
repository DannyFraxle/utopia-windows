using System.Runtime.InteropServices;

namespace Utopia.Sound;

/// <summary>
/// Plays the Roland MIDI stream on a GS synth (Windows' built-in one by default).
/// The game's instruments are custom MT-32 sounds, so each is mapped by name using gs-instruments.txt.
/// </summary>
public sealed class GsSynth : IDisposable
{
    private readonly record struct Voice(int Program, int Drum, int KeyShift, int BendRange, string Unmapped = null);

    private readonly nint handle;
    private readonly List<(string Name, int Program, int Drum)> map = new();
    private readonly Dictionary<int, Voice> instruments = new();
    private readonly Voice[] channels = new Voice[16];
    private readonly Dictionary<(int, int), (int Channel, int Note)> sounding = new();
    private readonly List<byte> message = new();
    private int status;
    private readonly HashSet<string> reported = new();

    [DllImport("winmm.dll")] private static extern int midiOutOpen(out nint handle, int device, nint callback, nint instance, int flags);
    [DllImport("winmm.dll")] private static extern int midiOutShortMsg(nint handle, int message);
    [DllImport("winmm.dll")] private static extern int midiOutReset(nint handle);
    [DllImport("winmm.dll")] private static extern int midiOutClose(nint handle);

    public GsSynth(string mapFile)
    {
        foreach (string line in File.Exists(mapFile) ? File.ReadAllLines(mapFile) : Array.Empty<string>())
        {
            var parts = line.Split('#')[0].Split('=');
            if (parts.Length != 2) continue;
            var value = parts[1].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (value.Length != 2 || !int.TryParse(value[1], out int number)) continue;
            map.Add((parts[0].Trim(), value[0] == "program" ? number : -1, value[0] == "drum" ? number : -1));
        }
        if (midiOutOpen(out handle, -1, 0, 0, 0) != 0)
        {
            handle = 0;
            Console.Error.WriteLine("could not open the MIDI synthesiser: there will be no sound");
        }
        for (int i = 0; i < 16; i++) channels[i] = new Voice(0, -1, 0, 12);
    }

    public void SetInstruments(IReadOnlyList<MusicPlayer.Instrument> loaded)
    {
        instruments.Clear();
        foreach (var i in loaded)
        {
            var entry = map.FirstOrDefault(m => i.Name.StartsWith(m.Name, StringComparison.OrdinalIgnoreCase));
            // Unused slots hold leftover data, so only complain if an unmapped instrument is actually played.
            string unmapped = entry.Name == null ? i.Name : null;
            if (unmapped != null) entry = ("", 0, -1);
            // MT-32 patches store the key shift around 24 (semitones)
            instruments[i.Program] = new Voice(entry.Program, entry.Drum, i.KeyShift - 24, i.BendRange, unmapped);
        }
    }

    private bool muted;

    /// <summary>Silence notes while still following instrument and controller changes.</summary>
    public bool Muted
    {
        get => muted;
        set
        {
            muted = value;
            if (value) for (int c = 0; c < 16; c++) Short(0xB0 | c, 123, 0);
        }
    }

    private void Short(int a, int b, int c = 0)
    {
        if (muted && (a & 0xF0) == 0x90) return;
        if (handle != 0) midiOutShortMsg(handle, a | b << 8 | c << 16);
    }

    /// <summary>Take one byte of the driver's output.</summary>
    public void Write(byte b)
    {
        if (b >= 0x80)
        {
            status = b;                 // system exclusive data is MT-32 specific and is dropped
            message.Clear();
            return;
        }
        if (status >= 0xF0) { Exclusive(b); return; }
        message.Add(b);
        int kind = status & 0xF0, channel = status & 0x0F;
        if (message.Count < (kind is 0xC0 or 0xD0 ? 1 : 2)) return;
        Play(kind, channel, message[0], message.Count > 1 ? message[1] : 0);
        message.Clear();
    }

    // The one exclusive message that matters is the MT-32 master volume (address 10 00 16).
    private void Exclusive(byte b)
    {
        message.Add(b);
        if (message.Count == 8 && message[0] == 0x41 && message[2] == 0x16 && message[3] == 0x12
            && message[4] == 0x10 && message[5] == 0 && message[6] == 0x16)
        {
            int volume = Math.Min(127, message[7] * 127 / 100);
            for (int c = 0; c < 16; c++) Short(0xB0 | c, 11, volume);      // expression scales every channel
        }
    }

    private void Play(int kind, int channel, int a, int b)
    {
        switch (kind)
        {
            case 0xC0:
                {
                    if (!instruments.TryGetValue(a, out var voice)) return;
                    channels[channel] = voice;
                    if (voice.Drum >= 0) return;
                    Short(0xC0 | channel, voice.Program);
                    Short(0xB0 | channel, 101, 0); Short(0xB0 | channel, 100, 0);   // pitch bend range
                    Short(0xB0 | channel, 6, voice.BendRange);
                }
                break;
            case 0x90 when b > 0:
                {
                    var voice = channels[channel];
                    if (voice.Unmapped != null && reported.Add(voice.Unmapped))
                        Console.Error.WriteLine($"no GS mapping for instrument '{voice.Unmapped}' (playing piano)");
                    // percussion goes to the drum channel
                    var target = voice.Drum >= 0 ? (9, voice.Drum) : (channel, Math.Clamp(a + voice.KeyShift, 0, 127));
                    sounding[(channel, a)] = target;
                    Short(0x90 | target.Item1, target.Item2, b);
                }
                break;
            case 0x80: case 0x90:
                if (sounding.Remove((channel, a), out var on)) Short(0x80 | on.Channel, on.Note);
                break;
            default:
                if (kind == 0xB0 && a == 0x7B)
                    foreach (var key in sounding.Keys.Where(k => k.Item1 == channel).ToList())
                    {
                        Short(0x80 | sounding[key].Channel, sounding[key].Note);
                        sounding.Remove(key);
                    }
                Short(kind | channel, a, b);
                break;
        }
    }

    public void Dispose()
    {
        if (handle == 0) return;
        midiOutReset(handle);
        midiOutClose(handle);
    }
}
