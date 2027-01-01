namespace Utopia.Sound;

/// <summary>Renders the Amiga tunes and effects to WAV files, for checking and for listening outside the game.</summary>
internal static class RenderAmiga
{
    public static int Run(string root, string directory)
    {
        var data = AmigaData.TryLoad(root);
        if (data == null) { Console.Error.WriteLine("the Amiga disk was not found"); return 1; }
        Directory.CreateDirectory(directory);
        var block = new float[2048];

        for (int t = 0; t < data.Tunes.Length; t++)
        {
            var player = new ModPlayer(data.Tunes[t], AmigaSound.Rate);
            var audio = new List<float>();
            while (audio.Count < AmigaSound.Rate * 2 * 60)
            {
                Array.Clear(block);
                player.Mix(block, 1);
                audio.AddRange(block);
            }
            Write(Path.Combine(directory, $"music{t + 1}.wav"), audio);
        }

        for (int i = 0; i < data.Effects.Count; i++)
        {
            var e = data.Effects[i];
            var audio = new List<float>();
            double position = 0, step = ModPlayer.PaulaClock / e.Period / AmigaSound.Rate;
            for (int n = 0; n < e.Frames * AmigaSound.Rate / 50; n++, position += step)
            {
                float value = e.Sample[(int)position % e.Sample.Length] / 128f * e.Volume / 64f * 0.5f;
                audio.Add(value);
                audio.Add(value);
            }
            Write(Path.Combine(directory, $"effect{i}.wav"), audio);
        }
        return 0;
    }

    private static void Write(string path, List<float> audio)
    {
        using var w = new BinaryWriter(File.Create(path));
        int bytes = audio.Count * 2;
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)2); w.Write(AmigaSound.Rate); w.Write(AmigaSound.Rate * 4); w.Write((short)4); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        foreach (float v in audio) w.Write((short)(Math.Clamp(v, -1f, 1f) * 32767));
        double peak = audio.Max(v => Math.Abs(v)), level = Math.Sqrt(audio.Average(v => (double)v * v));
        int clipped = audio.Count(v => Math.Abs(v) > 1);
        Console.WriteLine($"{Path.GetFileName(path)}: {audio.Count / 2.0 / AmigaSound.Rate:0.00} s, peak {peak:0.00}, average level {level:0.000}, clipped {clipped}");
    }
}
