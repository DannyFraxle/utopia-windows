using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Utopia.Map;

namespace Utopia.Effects;

/// <summary>Draws effects over the map window of the game's own screen.</summary>
internal sealed class GameScreenEffects(Machine machine) : IDisposable
{
    private const int Scale = 3, Width = 320 * Scale, Height = 200 * Scale;

    // Where the game puts its 256 x 159 map picture on the screen.
    private static readonly Rectangle Window = new(0, 0, 256, 159);

    private readonly GameMap map = new(machine);
    private readonly Bitmap picture = new(Width, Height, PixelFormat.Format32bppPArgb);
    private readonly Shaders shaders = new()
    {
        Width = Window.Right * Scale, Height = Window.Bottom * Scale,
        Under = new int[Window.Right * Scale * Window.Bottom * Scale], Frame = new int[Window.Right * Scale * Window.Bottom * Scale],
    };

    /// <summary>A copy of the screen with the effects on it, three times the size.</summary>
    public Bitmap Render(Bitmap screen, Teleports teleports)
    {
        using (var g = Graphics.FromImage(picture))
        {
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(screen, new Rectangle(0, 0, Width, Height));
        }
        var area = new Rectangle(0, 0, shaders.Width, shaders.Height);
        var data = picture.LockBits(area, ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
        for (int y = 0; y < area.Height; y++)
            Marshal.Copy(data.Scan0 + y * data.Stride, shaders.Under, y * area.Width, area.Width);
        shaders.Under.CopyTo(shaders.Frame, 0);

        var (column, row) = map.View;
        var (x, bottom) = MapRenderer.Position(column, row);
        teleports.Render(shaders, new PointF(x - 112 - Window.X, bottom - 38 - Window.Y), Scale);

        for (int y = 0; y < area.Height; y++)
            Marshal.Copy(shaders.Frame, y * area.Width, data.Scan0 + y * data.Stride, area.Width);
        picture.UnlockBits(data);
        return picture;
    }

    public void Dispose() => picture.Dispose();
}
