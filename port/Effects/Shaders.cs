namespace Utopia.Effects;

/// <summary>
/// The pixel effects themselves: each works out a colour for every pixel it covers, on the finished
/// picture. Light is added to what is there, so effects brighten the art rather than paint over it.
/// </summary>
internal sealed class Shaders
{
    public int[] Frame;          // the picture being built, ARGB
    public int[] Under;          // the same picture without effects, for effects that bend it
    public int Width, Height;

    // Which parts of the map stand in front of others (MapRenderer's depth), and the window's place on it.
    public ushort[] Depth;
    public int DepthWidth;
    public PointF From;
    public float Zoom;

    /// <summary>Whether something nearer than this level covers a point of the window.</summary>
    public bool Hidden(float x, float y, int level)
    {
        if (Depth == null || level == int.MaxValue) return false;
        int wx = (int)(From.X + (x + 0.5f) / Zoom), wy = (int)(From.Y + (y + 0.5f) / Zoom);
        int at = wy * DepthWidth + wx;
        return wx >= 0 && wx < DepthWidth && (uint)at < (uint)Depth.Length && Depth[at] > level;
    }

    public bool Sees(float x, float y, float reach) =>
        x + reach >= 0 && y + reach >= 0 && x - reach < Width && y - reach < Height;

    private void Add(int at, Color colour, float k)
    {
        int p = Frame[at];
        int r = (p >> 16 & 255) + (int)(colour.R * k), g = (p >> 8 & 255) + (int)(colour.G * k), b = (p & 255) + (int)(colour.B * k);
        Frame[at] = unchecked((int)0xFF000000) | Math.Min(r, 255) << 16 | Math.Min(g, 255) << 8 | Math.Min(b, 255);
    }

    private (int, int, int, int) Box(float left, float top, float right, float bottom) =>
        (Math.Max(0, (int)left), Math.Max(0, (int)top), Math.Min(Width - 1, (int)right), Math.Min(Height - 1, (int)bottom));

    /// <summary>A soft round light.</summary>
    public void Glow(float cx, float cy, float radius, Color colour, float strength, int level = int.MaxValue)
    {
        if (radius < 0.5f || strength <= 0.01f || !Sees(cx, cy, radius)) return;
        var (left, top, right, bottom) = Box(cx - radius, cy - radius, cx + radius, cy + radius);
        float scale = 1 / (radius * radius);
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                float d = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) * scale;
                if (d < 1 && !Hidden(x, y, level)) Add(y * Width + x, colour, (1 - d) * (1 - d) * strength);
            }
    }

    /// <summary>A glowing line with a white-hot middle, brightest towards b.</summary>
    public void Beam(PointF a, PointF b, float radius, Color colour, float strength)
    {
        var (left, top, right, bottom) = Box(Math.Min(a.X, b.X) - radius, Math.Min(a.Y, b.Y) - radius,
            Math.Max(a.X, b.X) + radius, Math.Max(a.Y, b.Y) + radius);
        float dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
        if (length < 1) return;
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                float along = Math.Clamp(((x - a.X) * dx + (y - a.Y) * dy) / length, 0, 1);
                float ox = x - a.X - dx * along, oy = y - a.Y - dy * along;
                float d = MathF.Sqrt(ox * ox + oy * oy) / radius;
                if (d >= 1) continue;
                float k = (1 - d) * (1 - d) * strength * (0.3f + 0.7f * along);
                Add(y * Width + x, colour, k);
                if (d < 0.25f) Add(y * Width + x, Color.White, k * 0.8f);
            }
    }

    /// <summary>A shock wave: the picture is pushed outwards along an expanding ring, which also glows.</summary>
    public void Ring(float cx, float cy, float radius, float thickness, float push, Color colour, float strength)
    {
        float outer = radius + thickness;
        if (!Sees(cx, cy, outer) || radius <= 0) return;
        var (left, top, right, bottom) = Box(cx - outer, cy - outer / 2, cx + outer, cy + outer / 2);
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                // Twice as wide as high, to lie flat on the isometric ground.
                float ox = x - cx, oy = (y - cy) * 2, distance = MathF.Sqrt(ox * ox + oy * oy);
                float d = MathF.Abs(distance - radius) / thickness;
                if (d >= 1 || distance < 1) continue;
                float wave = (1 - d) * (1 - d);
                int sx = Math.Clamp(x - (int)(ox / distance * push * wave), 0, Width - 1);
                int sy = Math.Clamp(y - (int)(oy / distance * push * wave / 2), 0, Height - 1);
                Frame[y * Width + x] = Under[sy * Width + sx];
                Add(y * Width + x, colour, wave * strength);
            }
    }

    /// <summary>A soft round cloud of a colour, laid over the picture.</summary>
    public void Puff(float cx, float cy, float radius, Color colour, float strength)
    {
        if (radius < 0.5f || strength <= 0.01f || !Sees(cx, cy, radius)) return;
        var (left, top, right, bottom) = Box(cx - radius, cy - radius, cx + radius, cy + radius);
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                float d = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (radius * radius);
                if (d >= 1) continue;
                float k = MathF.Min(1, (1 - d) * 1.6f) * strength;
                int p = Frame[y * Width + x];
                int r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255;
                Frame[y * Width + x] = unchecked((int)0xFF000000)
                    | (int)(r + (colour.R - r) * k) << 16 | (int)(g + (colour.G - g) * k) << 8 | (int)(b + (colour.B - b) * k);
            }
    }

    /// <summary>Darkens a round patch: smoke.</summary>
    public void Smoke(float cx, float cy, float radius, float strength)
    {
        if (radius < 0.5f || !Sees(cx, cy, radius)) return;
        var (left, top, right, bottom) = Box(cx - radius, cy - radius, cx + radius, cy + radius);
        for (int y = top; y <= bottom; y++)
            for (int x = left; x <= right; x++)
            {
                float d = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (radius * radius);
                if (d >= 1) continue;
                float k = (1 - d) * strength;
                int p = Frame[y * Width + x];
                int r = p >> 16 & 255, g = p >> 8 & 255, b = p & 255;
                Frame[y * Width + x] = unchecked((int)0xFF000000)
                    | (int)(r + (40 - r) * k) << 16 | (int)(g + (34 - g) * k) << 8 | (int)(b + (32 - b) * k);
            }
    }

    /// <summary>
    /// The transporter: a column of light with bands rising through it, and the picture inside it
    /// broken into shifting strips. progress runs from 0 to 1.
    /// </summary>
    public void Transport(float cx, float ground, float half, float tall, Color colour, float progress, float time)
    {
        var (left, top, right, bottom) = Box(cx - half, ground - tall, cx + half, ground);
        float fade = MathF.Sin(MathF.PI * Math.Clamp(progress, 0, 1));
        for (int y = top; y <= bottom; y++)
        {
            float up = (ground - y) / tall;
            int shift = (int)(MathF.Sin(y * 0.9f + time * 31) * half * 0.35f * fade * (1 - progress));
            float band = 0.5f + 0.5f * MathF.Sin(up * 22 - time * 14);
            for (int x = left; x <= right; x++)
            {
                float across = MathF.Abs(x - cx) / half;
                if (across >= 1) continue;
                // A round foot, fading into the ground.
                float foot = (ground - y - half * 0.4f * (1 - MathF.Sqrt(1 - across * across))) / (half * 0.5f);
                if (foot <= 0) continue;
                // The strips move most in the middle, so the column has no edges.
                int slide = (int)(shift * (1 - across * across) * (1 - up) * MathF.Min(foot, 1));
                Frame[y * Width + x] = Under[y * Width + Math.Clamp(x + slide, 0, Width - 1)];
                uint noise = (uint)(x / 2 * 374761393 + y / 2 * 668265263 + (int)(time * 25) * 1274126177);
                noise = (noise ^ noise >> 13) * 1103515245;
                float sparkle = noise >> 26 == 0 ? 1.5f : 0;
                Add(y * Width + x, colour, fade * (1 - across * across) * (1 - up * up) * MathF.Min(foot, 1) * (0.25f + 0.5f * band * band + sparkle));
            }
        }
    }

    /// <summary>
    /// A cut-out picture breaking into rising specks of light. apart runs from 0 (whole) to 1 (gone);
    /// run it backwards to put the picture together.
    /// </summary>
    public void Dissolve(uint[] patch, int columns, int rows, float left, float top, float zoom, float apart, Color colour)
    {
        apart = Math.Clamp(apart, 0, 1);
        float rise = apart * apart * 30 * zoom;
        var (x0, y0, x1, y1) = Box(left, top - rise * 2, left + columns * zoom, top + rows * zoom);
        for (int y = y0; y <= y1; y++)
            for (int x = x0; x <= x1; x++)
            {
                int column = (int)((x - left) / zoom);
                if (column < 0 || column >= columns) continue;
                // Each column of the picture drifts up at its own speed.
                float speed = 0.5f + (column * 37 % 16) / 10f;
                int row = (int)MathF.Floor((y + rise * speed - top) / zoom);
                if (row < 0 || row >= rows || patch[row * columns + column] == 0) continue;
                uint noise = (uint)(column * 374761393 + row * 668265263);
                noise = (noise ^ noise >> 13) * 1103515245;
                if ((noise >> 24) / 256f < apart) continue;
                Frame[y * Width + x] = unchecked((int)patch[row * columns + column]);
                Add(y * Width + x, colour, apart * 1.4f);
            }
    }
}
