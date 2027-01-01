namespace Utopia.Sound;

/// <summary>The Amiga music and effects, answering the same requests the game makes of the Roland player.</summary>
public sealed class AmigaSound
{
    public const int Rate = 44100;

    private sealed class Effect
    {
        public AmigaEffect Data;
        public double Position;
        public int Remaining;
        public float Volume;
    }

    private readonly AmigaData data;
    private readonly Dictionary<int, (int Effect, int Percent)> effectMap = new();
    private readonly List<Effect> effects = new();
    private readonly object gate = new();
    private ModPlayer tune;
    private float volume = 1, fadePerSample;
    private readonly Reverb room = new();
    private bool reverb = true;      // on unless turned off with F5

    /// <summary>Reverberation on the tunes (not the effects).</summary>
    public bool Reverb
    {
        get { lock (gate) return reverb; }
        set { lock (gate) { reverb = value; room.Clear(); } }
    }

    public volatile bool Muted;

    /// <summary>How many times the tune now playing has come to its end.</summary>
    public int Passes { get { lock (gate) return tune?.Passes ?? 0; } }

    /// <summary>Set while the game has its sound timer stopped.</summary>
    public volatile bool Paused;

    /// <summary>Which file the game loaded: 0-3 for music1-4, or -1 for the effects file.</summary>
    private int file = -1;

    public AmigaSound(AmigaData amiga, string mapFile)
    {
        data = amiga;
        // lines of "game effect = amiga effect [volume percent]"
        foreach (string line in File.Exists(mapFile) ? File.ReadAllLines(mapFile) : Array.Empty<string>())
        {
            var parts = line.Split('#')[0].Split('=');
            if (parts.Length != 2 || !int.TryParse(parts[0], out int from)) continue;
            var to = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (to.Length == 0 || !int.TryParse(to[0], out int effect) || effect < 0 || effect >= data.Effects.Count) continue;
            effectMap[from] = (effect, to.Length > 1 && int.TryParse(to[1], out int percent) ? percent : 100);
        }
    }

    public void Load(int musicIndex) { lock (gate) { file = musicIndex; tune = null; effects.Clear(); } }

    public void Play(int sound)
    {
        lock (gate)
        {
            if (file >= 0 && file < data.Tunes.Length)
            {
                tune = new ModPlayer(data.Tunes[file], Rate);
                volume = 1; fadePerSample = 0;
                return;
            }
            if (!effectMap.TryGetValue(sound, out var m)) return;
            var e = data.Effects[m.Effect];
            if (effects.Count >= 4) effects.RemoveAt(0);
            effects.Add(new Effect { Data = e, Remaining = e.Frames * Rate / 50, Volume = e.Volume / 64f * m.Percent / 100f });
        }
    }

    public void Stop() { lock (gate) { tune = null; effects.Clear(); } }

    /// <summary>The game's fade: its volume (0-75) drops by <paramref name="step"/> every other 50 Hz tick.</summary>
    public void FadeOut(int step)
    {
        if (step <= 0) return;
        lock (gate) fadePerSample = 1f / (75f / step * 2 / 50 * Rate);
    }

    public void Render(float[] buffer)
    {
        Array.Clear(buffer);
        if (Paused) return;
        lock (gate)
        {
            if (tune != null)
            {
                tune.Mix(buffer, volume);
                volume = Math.Max(0, volume - fadePerSample * buffer.Length / 2);
                if (volume == 0) tune = null;
            }
            if (reverb) room.Process(buffer);       // before the effects go in; rings on after a tune stops
            foreach (var e in effects)
            {
                double step = ModPlayer.PaulaClock / e.Data.Period / Rate;
                var sample = e.Data.Sample;
                for (int i = 0; i < buffer.Length && e.Remaining > 0; i += 2, e.Remaining--)
                {
                    float value = sample[(int)e.Position % sample.Length] / 128f * e.Volume * 0.5f;
                    buffer[i] += value;
                    buffer[i + 1] += value;
                    e.Position = (e.Position + step) % sample.Length;
                }
            }
            effects.RemoveAll(e => e.Remaining <= 0);
        }
        if (Muted) Array.Clear(buffer);
    }
}
