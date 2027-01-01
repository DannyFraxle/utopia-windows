namespace Utopia.Sound;

/// <summary>
/// A room for the sound to play in, of the kind a MIDI module adds: eight feeding-back delays side by side,
/// then four that smear them out (the well-known Freeverb arrangement). Works on 44.1 kHz stereo.
/// </summary>
internal sealed class Reverb
{
    // Change these to taste: how long it rings (under 1), how soon the top dies away, and how much is heard.
    private const float Length = 0.68f, Damping = 0.55f, Wet = 0.55f, Feed = 0.015f, Smear = 0.5f, Headroom = 0.9f;

    private static readonly int[] CombSizes = [1116, 1188, 1277, 1356, 1422, 1491, 1557, 1617], PassSizes = [556, 441, 341, 225];
    private const int Spread = 23;          // the right side's delays are this much longer, which widens it

    private sealed class Delay(int size)
    {
        public readonly float[] Line = new float[size];
        public int At;
        public float Held;
    }

    private readonly Delay[][] combs = [Make(CombSizes, 0), Make(CombSizes, Spread)];
    private readonly Delay[][] passes = [Make(PassSizes, 0), Make(PassSizes, Spread)];

    private static Delay[] Make(int[] sizes, int extra) => sizes.Select(s => new Delay(s + extra)).ToArray();

    /// <summary>Forget what is still ringing.</summary>
    public void Clear()
    {
        foreach (var d in combs.Concat(passes).SelectMany(side => side))
        {
            Array.Clear(d.Line);
            d.Held = 0;
        }
    }

    /// <summary>Add the reverberation of a stereo buffer (left, right, ...) to it.</summary>
    public void Process(float[] buffer)
    {
        for (int i = 0; i < buffer.Length; i += 2)
        {
            float input = (buffer[i] + buffer[i + 1]) * Feed;
            for (int side = 0; side < 2; side++)
            {
                float sum = 0;
                foreach (var d in combs[side])
                {
                    float value = d.Line[d.At];
                    d.Held = value * (1 - Damping) + d.Held * Damping;
                    if (MathF.Abs(d.Held) < 1e-15f) d.Held = 0;      // tiny numbers are very slow to work with
                    d.Line[d.At] = input + d.Held * Length;
                    if (++d.At == d.Line.Length) d.At = 0;
                    sum += value;
                }
                foreach (var d in passes[side])
                {
                    float value = d.Line[d.At];
                    d.Line[d.At] = sum + value * Smear;
                    if (++d.At == d.Line.Length) d.At = 0;
                    sum = value - sum;
                }
                buffer[i + side] = (buffer[i + side] + sum * Wet) * Headroom;
            }
        }
    }
}
