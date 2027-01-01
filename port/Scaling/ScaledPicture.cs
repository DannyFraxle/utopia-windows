using System.Drawing.Imaging;

namespace Utopia.Scaling;

/// <summary>A picture kept three times enlarged by ScaleFX, redone only when the original changes.</summary>
internal sealed class ScaledPicture(int width, int height) : IDisposable
{
    private readonly ScaleFx scaler = new();
    private readonly uint[] last = new uint[width * height];
    private readonly uint[] large = new uint[width * height * ScaleFx.Factor * ScaleFx.Factor];
    private bool drawn;

    public Bitmap Bitmap { get; } = new(width * ScaleFx.Factor, height * ScaleFx.Factor, PixelFormat.Format32bppPArgb);

    /// <summary>True if the picture changed.</summary>
    public bool Update(uint[] pixels)
    {
        if (drawn && pixels.AsSpan().SequenceEqual(last)) return false;
        pixels.CopyTo(last, 0);
        scaler.Scale(last, width, height, large);
        Screen_.Fill(Bitmap, large);
        drawn = true;
        return true;
    }

    public void Dispose() => Bitmap.Dispose();
}
