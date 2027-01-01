using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Utopia.Scaling;

namespace Utopia.Ui;

/// <summary>
/// The game's own mouse pointer made into a Windows cursor, so that it moves with the mouse whatever
/// the game is doing and there is only one of it.
/// </summary>
internal sealed class GamePointer(Machine machine) : IDisposable
{
    private const int Size = 10, Pad = 2, Padded = Size + 2 * Pad;
    private const uint Clear = 0x00FF00FF;

    private readonly ScaleFx scaler = new();
    private int version = -1;
    private float scale;
    private IntPtr handle;
    private Cursor cursor;

    /// <summary>The cursor at this scale; true if it is a new one.</summary>
    public bool Update(float wanted, uint[] palette, out Cursor result)
    {
        wanted = Math.Clamp(MathF.Round(wanted * 4) / 4, 1, 12);
        bool changed = cursor == null || version != machine.PointerVersion || scale != wanted;
        if (changed)
        {
            version = machine.PointerVersion;
            scale = wanted;
            var old = (cursor, handle);
            handle = Create(palette);
            cursor = new Cursor(handle);
            result = cursor;
            old.cursor?.Dispose();
            if (old.handle != IntPtr.Zero) DestroyIcon(old.handle);
        }
        result = cursor;
        return changed;
    }

    private IntPtr Create(uint[] palette)
    {
        // Smoothed like the rest of the art. Before the game first draws it, the cursor is empty.
        var small = new uint[Padded * Padded];
        Array.Fill(small, Clear);
        for (int y = 0; y < Size; y++)
            for (int x = 0; x < Size; x++)
            {
                byte c = machine.Pointer[y * Size + x];
                if (c != 0) small[(y + Pad) * Padded + x + Pad] = palette[c] | 0xFF000000;
            }
        const int Large = Padded * ScaleFx.Factor;
        var large = new uint[Large * Large];
        scaler.Scale(small, Padded, Padded, large);
        for (int i = 0; i < large.Length; i++)
            if ((large[i] & 0xFFFFFF) == Clear) large[i] = 0;

        using var source = new Bitmap(Large, Large, PixelFormat.Format32bppArgb);
        Screen_.Fill(source, large);
        int side = (int)MathF.Ceiling(Size * scale);
        using var picture = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(picture))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
            g.DrawImage(source, new RectangleF(0, 0, Size * scale, Size * scale),
                new RectangleF(Pad * ScaleFx.Factor, Pad * ScaleFx.Factor, Size * ScaleFx.Factor, Size * ScaleFx.Factor), GraphicsUnit.Pixel);
        }

        // An icon handle made a cursor, with its point at the top left.
        IntPtr icon = picture.GetHicon();
        GetIconInfo(icon, out var info);
        info.IsIcon = false;
        info.X = info.Y = 0;
        IntPtr made = CreateIconIndirect(ref info);
        DeleteObject(info.Mask);
        DeleteObject(info.Colour);
        DestroyIcon(icon);
        return made;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IconInfo
    {
        [MarshalAs(UnmanagedType.Bool)] public bool IsIcon;
        public int X, Y;
        public IntPtr Mask, Colour;
    }

    [DllImport("user32.dll")] private static extern bool GetIconInfo(IntPtr icon, out IconInfo info);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconIndirect(ref IconInfo info);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

    public void Dispose()
    {
        cursor?.Dispose();
        if (handle != IntPtr.Zero) DestroyIcon(handle);
    }
}
