// ScaleFX, by Sp00kyFox (ScaleFX@web.de), ported from the libretro slang shaders
// (edge-smoothing/scalefx, passes 0-4, default settings) to C#.
//
// Copyright (c) 2016 Sp00kyFox - ScaleFX@web.de
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in
// all copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
// THE SOFTWARE.

namespace Utopia.Scaling;

/// <summary>
/// Makes pixel art three times larger, turning stair-stepped edges into smooth slopes using only
/// colours already in the picture. One instance keeps its working memory; do not share it between threads.
/// </summary>
internal sealed class ScaleFx
{
    public const int Factor = 3;
    private const float Threshold = 0.5f;

    // A few threads do the job quickly; more only add waiting about.
    private static readonly ParallelOptions Threads = new() { MaxDegreeOfParallelism = 4 };

    private uint[] source;
    private int width, height;
    private float[] metric = [], strength = [];        // four values a pixel
    private ushort[] junctions = [];                   // corner, horizontal, vertical, orientation: 4 bits each
    private uint[] tags = [];                          // four corner and four middle choices, 4 bits each

    /// <summary>
    /// Enlarges by 3, or by 9 with two passes: the second turns the small steps left by the first into
    /// slopes, for looking closely. target must hold the result; between holds the first pass of two.
    /// </summary>
    public void Scale(uint[] pixels, int w, int h, uint[] target, int passes, uint[] between)
    {
        if (passes == 1) { Scale(pixels, w, h, target); return; }
        Scale(pixels, w, h, between);
        Scale(between, w * Factor, h * Factor, target);
    }

    /// <summary>target must hold (3 x width) by (3 x height) pixels.</summary>
    public void Scale(uint[] pixels, int w, int h, uint[] target)
    {
        source = pixels;
        width = w;
        height = h;
        if (tags.Length < w * h)
        {
            metric = new float[w * h * 4];
            strength = new float[w * h * 4];
            junctions = new ushort[w * h];
            tags = new uint[w * h];
        }
        Parallel.For(0, h, Threads, Metric);
        Parallel.For(0, h, Threads, Strength);
        Parallel.For(0, h, Threads, Resolve);
        Parallel.For(0, h, Threads, Level);
        Parallel.For(0, h, Threads, y => Output(y, target));
    }

    /// <summary>Position of a pixel, holding to the picture's edge outside it.</summary>
    private int At(int x, int y) => Math.Clamp(y, 0, height - 1) * width + Math.Clamp(x, 0, width - 1);

    // ---- pass 0: how different each pixel is from its neighbours ----

    private static float Distance(uint a, uint b)
    {
        if (a == b) return 0;
        const float Unit = 1f / 255;
        float ar = (a >> 16 & 255) * Unit, br = (b >> 16 & 255) * Unit;
        float r = 0.5f * (ar + br);
        float dr = ar - br, dg = ((a >> 8 & 255) - (float)(b >> 8 & 255)) * Unit, db = ((a & 255) - (float)(b & 255)) * Unit;
        return MathF.Sqrt((2 + r) * dr * dr + 4 * dg * dg + (3 - r) * db * db) / 3;
    }

    private void Metric(int y)
    {
        for (int x = 0; x < width; x++)
        {
            uint e = source[At(x, y)];
            int o = (y * width + x) * 4;
            metric[o] = Distance(e, source[At(x - 1, y - 1)]);
            metric[o + 1] = Distance(e, source[At(x, y - 1)]);
            metric[o + 2] = Distance(e, source[At(x + 1, y - 1)]);
            metric[o + 3] = Distance(e, source[At(x + 1, y)]);
        }
    }

    // ---- pass 1: strength of each candidate corner ----

    private static float Corner(float d, float ax, float ay, float bx, float by)
    {
        float diff = ax - ay;
        float first = MathF.Max(Threshold - d, 0) / Threshold;
        float second = Math.Clamp(1 - d + (MathF.Min(ax, bx) + ax > MathF.Min(ay, by) + ay ? diff : -diff), 0, 1);
        return first * second * (ax * ay);
    }

    private void Strength(int y)
    {
        float[] m = metric;
        for (int x = 0; x < width; x++)
        {
            int a = At(x - 1, y - 1) * 4, b = At(x, y - 1) * 4;
            int d = At(x - 1, y) * 4, e = At(x, y) * 4, f = At(x + 1, y) * 4;
            int g = At(x - 1, y + 1) * 4, h = At(x, y + 1) * 4, i = At(x + 1, y + 1) * 4;
            int o = (y * width + x) * 4;
            strength[o] = Corner(m[d + 2], m[d + 3], m[e + 1], m[a + 3], m[d + 1]);
            strength[o + 1] = Corner(m[f], m[e + 3], m[e + 1], m[b + 3], m[f + 1]);
            strength[o + 2] = Corner(m[h + 2], m[e + 3], m[h + 1], m[h + 3], m[i + 1]);
            strength[o + 3] = Corner(m[h], m[d + 3], m[h + 1], m[g + 3], m[g + 1]);
        }
    }

    // ---- pass 2: settle which corners win where four pixels meet ----

    /// <summary>Which of the four pixels round a junction dominate it. s and corner give each one's strength.</summary>
    private int Vote(int p0, int c0, int p1, int c1, int p2, int c2, int p3, int c3, Span<float> s)
    {
        Span<float> dominance = stackalloc float[4];
        Span<int> pixel = [p0, p1, p2, p3];
        Span<int> corner = [c0, c1, c2, c3];
        for (int i = 0; i < 4; i++)
        {
            int at = pixel[i] * 4, k = corner[i];
            s[i] = strength[at + k];
            dominance[i] = 2 * strength[at + k] - strength[at + (k + 3 & 3)] - strength[at + (k + 1 & 3)];
        }
        int won = 0;
        for (int i = 0; i < 4; i++)
        {
            float next = dominance[i + 1 & 3], previous = dominance[i + 3 & 3];
            if (dominance[i] > 0 && (next <= 0 && previous <= 0 || dominance[i] + dominance[i + 2 & 3] > next + previous))
                won |= 1 << i;
        }
        return won;
    }

    /// <summary>Gives a pixel the corner at a junction if it won, or may have it without contradiction.</summary>
    private static bool Inject(int won, ReadOnlySpan<float> s, int own)
    {
        if ((won & 1 << own) != 0) return true;
        int opposite = own + 2 & 3, left = own + 1 & 3, right = own + 3 & 3;
        return (won & (1 << left | 1 << right)) == 0 && s[own] > 0
            && ((won & 1 << opposite) != 0 || s[own] + s[opposite] > s[left] + s[right]);
    }

    private static bool Clear(float cx, float cy, float ax, float ay, float bx, float by) =>
        cx >= MathF.Max(MathF.Min(ax, ay), MathF.Min(bx, by)) && cy >= MathF.Max(MathF.Min(ax, by), MathF.Min(bx, ay));

    private void Resolve(int y)
    {
        float[] m = metric;
        Span<float> sx = stackalloc float[4], sy = stackalloc float[4], sz = stackalloc float[4], sw = stackalloc float[4];
        for (int x = 0; x < width; x++)
        {
            int a = At(x - 1, y - 1), b = At(x, y - 1), c = At(x + 1, y - 1);
            int d = At(x - 1, y), e = At(x, y), f = At(x + 1, y);
            int g = At(x - 1, y + 1), h = At(x, y + 1), i = At(x + 1, y + 1);

            // The junctions at this pixel's four corners.
            int jx = Vote(a, 2, b, 3, e, 0, d, 1, sx);
            int jy = Vote(b, 2, c, 3, f, 0, e, 1, sy);
            int jz = Vote(e, 2, f, 3, i, 0, h, 1, sz);
            int jw = Vote(d, 2, e, 3, h, 0, g, 1, sw);

            int raw = (Inject(jx, sx, 2) ? 1 : 0) | (Inject(jy, sy, 3) ? 2 : 0)
                    | (Inject(jz, sz, 0) ? 4 : 0) | (Inject(jw, sw, 1) ? 8 : 0);

            // Single pixels and ends of lines.
            int own = (jx >> 2 & 1) | (jy >> 3 & 1) << 1 | (jz & 1) << 2 | (jw >> 1 & 1) << 3;
            int corners = 0;
            for (int k = 0; k < 4; k++)
                if ((raw >> k & 1) != 0 && ((own >> k & 1) != 0 || (raw >> (k + 3 & 3) & raw >> (k + 1 & 3) & 1) == 0))
                    corners |= 1 << k;

            int A = a * 4, B = b * 4, D = d * 4, E = e * 4, F = f * 4, G = g * 4, H = h * 4, I = i * 4;
            int clear = (Clear(m[D + 2], m[E], m[D + 3], m[E + 1], m[A + 3], m[D + 1]) ? 1 : 0)
                      | (Clear(m[F], m[E + 2], m[E + 3], m[E + 1], m[B + 3], m[F + 1]) ? 2 : 0)
                      | (Clear(m[H + 2], m[I], m[E + 3], m[H + 1], m[H + 3], m[I + 1]) ? 4 : 0)
                      | (Clear(m[H], m[G + 2], m[D + 3], m[H + 1], m[G + 3], m[G + 1]) ? 8 : 0);

            int horizontal = 0, vertical = 0, orientation = 0;
            void Edge(int k, float across, float down, float acrossMore, float downMore)
            {
                if (across + acrossMore > down + downMore) orientation |= 1 << k;
                if (across < down) horizontal |= clear & 1 << k;
                if (across > down) vertical |= clear & 1 << k;
            }
            Edge(0, MathF.Min(m[D + 3], m[A + 3]), MathF.Min(m[E + 1], m[D + 1]), m[D + 3], m[E + 1]);
            Edge(1, MathF.Min(m[E + 3], m[B + 3]), MathF.Min(m[E + 1], m[F + 1]), m[E + 3], m[E + 1]);
            Edge(2, MathF.Min(m[E + 3], m[H + 3]), MathF.Min(m[H + 1], m[I + 1]), m[E + 3], m[H + 1]);
            Edge(3, MathF.Min(m[D + 3], m[G + 3]), MathF.Min(m[H + 1], m[G + 1]), m[D + 3], m[H + 1]);

            junctions[y * width + x] = (ushort)(corners | horizontal << 4 | vertical << 8 | orientation << 12);
        }
    }

    // ---- pass 3: how long each slope is, and so which neighbour each of the nine new pixels copies ----

    /// <summary>The flags of one pixel, named as in the shader: corners, horizontal, vertical, orientation.</summary>
    private readonly struct Flags(ushort v)
    {
        public bool Cx => (v & 0x0001) != 0; public bool Cy => (v & 0x0002) != 0;
        public bool Cz => (v & 0x0004) != 0; public bool Cw => (v & 0x0008) != 0;
        public bool Hx => (v & 0x0010) != 0; public bool Hy => (v & 0x0020) != 0;
        public bool Hz => (v & 0x0040) != 0; public bool Hw => (v & 0x0080) != 0;
        public bool Vx => (v & 0x0100) != 0; public bool Vy => (v & 0x0200) != 0;
        public bool Vz => (v & 0x0400) != 0; public bool Vw => (v & 0x0800) != 0;
        public bool Ox => (v & 0x1000) != 0; public bool Oy => (v & 0x2000) != 0;
        public bool Oz => (v & 0x4000) != 0; public bool Ow => (v & 0x8000) != 0;
    }

    private void Level(int y)
    {
        for (int x = 0; x < width; x++)
        {
            var E = new Flags(junctions[y * width + x]);
            // With no corner here, none of the nine new pixels can take a neighbour's colour.
            if ((junctions[y * width + x] & 15) == 0) { tags[y * width + x] = 0; continue; }

            Flags D = new(junctions[At(x - 1, y)]), D0 = new(junctions[At(x - 2, y)]), D1 = new(junctions[At(x - 3, y)]);
            Flags F = new(junctions[At(x + 1, y)]), F0 = new(junctions[At(x + 2, y)]), F1 = new(junctions[At(x + 3, y)]);
            Flags B = new(junctions[At(x, y - 1)]), B0 = new(junctions[At(x, y - 2)]), B1 = new(junctions[At(x, y - 3)]);
            Flags H = new(junctions[At(x, y + 1)]), H0 = new(junctions[At(x, y + 2)]), H1 = new(junctions[At(x, y + 3)]);

            // level 1 corners ("filter corners" on)
            bool l1x = E.Cx, l1y = E.Cy, l1z = E.Cz, l1w = E.Cw;

            // level 2 middles
            bool l2xx = E.Cx && E.Hy && D.Cz, l2xy = E.Cy && E.Hx && F.Cw;
            bool l2yx = E.Cy && E.Vz && B.Cw, l2yy = E.Cz && E.Vy && H.Cx;
            bool l2zx = E.Cw && E.Hz && D.Cy, l2zy = E.Cz && E.Hw && F.Cx;
            bool l2wx = E.Cx && E.Vw && B.Cz, l2wy = E.Cw && E.Vx && H.Cy;

            // level 3 corners
            bool l3xx = l2xy && D.Hy && D.Hx && F.Hz, l3xy = l2wy && B.Vw && B.Vx && H.Vz;
            bool l3yx = l2xx && F.Hx && F.Hy && D.Hw, l3yy = l2yy && B.Vz && B.Vy && H.Vw;
            bool l3zx = l2zx && F.Hw && F.Hz && D.Hx, l3zy = l2yx && H.Vy && H.Vz && B.Vx;
            bool l3wx = l2zy && D.Hz && D.Hw && F.Hy, l3wy = l2wx && H.Vx && H.Vw && B.Vy;

            // level 4 corners
            bool l4xx = D.Cx && D.Hy && E.Hx && E.Hy && F.Hx && F.Hy && D0.Cz && D0.Hw;
            bool l4xy = B.Cx && B.Vw && E.Vx && E.Vw && H.Vx && H.Vw && B0.Cz && B0.Vy;
            bool l4yx = F.Cy && F.Hx && E.Hy && E.Hx && D.Hy && D.Hx && F0.Cw && F0.Hz;
            bool l4yy = B.Cy && B.Vz && E.Vy && E.Vz && H.Vy && H.Vz && B0.Cw && B0.Vx;
            bool l4zx = F.Cz && F.Hw && E.Hz && E.Hw && D.Hz && D.Hw && F0.Cx && F0.Hy;
            bool l4zy = H.Cz && H.Vy && E.Vz && E.Vy && B.Vz && B.Vy && H0.Cx && H0.Vw;
            bool l4wx = D.Cw && D.Hz && E.Hw && E.Hz && F.Hw && F.Hz && D0.Cy && D0.Hx;
            bool l4wy = H.Cw && H.Vx && E.Vw && E.Vx && B.Vw && B.Vx && H0.Cy && H0.Vz;

            // level 5 middles
            bool l5xx = l4xx && F0.Hx && F0.Hy && D1.Hz && D1.Hw, l5xy = l4yx && D0.Hy && D0.Hx && F1.Hw && F1.Hz;
            bool l5yx = l4yy && H0.Vy && H0.Vz && B1.Vw && B1.Vx, l5yy = l4zy && B0.Vz && B0.Vy && H1.Vx && H1.Vw;
            bool l5zx = l4wx && F0.Hw && F0.Hz && D1.Hy && D1.Hx, l5zy = l4zx && D0.Hz && D0.Hw && F1.Hx && F1.Hy;
            bool l5wx = l4xy && H0.Vx && H0.Vw && B1.Vz && B1.Vy, l5wy = l4wy && B0.Vw && B0.Vx && H1.Vy && H1.Vz;

            // level 6 corners
            bool l6xx = l5xy && D1.Hy && D1.Hx, l6xy = l5wy && B1.Vw && B1.Vx;
            bool l6yx = l5xx && F1.Hx && F1.Hy, l6yy = l5yy && B1.Vz && B1.Vy;
            bool l6zx = l5zx && F1.Hw && F1.Hz, l6zy = l5yx && H1.Vy && H1.Vz;
            bool l6wx = l5zy && D1.Hz && D1.Hw, l6wy = l5wx && H1.Vx && H1.Vw;

            // which pixel each one copies: 0 = E, 1 = D, 2 = D0, 3 = F, 4 = F0, 5 = B, 6 = B0, 7 = H, 8 = H0
            int cx = l1x && E.Ox || l3xx && E.Oy || l4xx && D.Ox || l6xx && F.Oy ? 5
                : l1x || l3xy && !E.Ow || l4xy && !B.Ox || l6xy && !H.Ow ? 1
                : l3xx ? 3 : l3xy ? 7 : l4xx ? 2 : l4xy ? 6 : l6xx ? 4 : l6xy ? 8 : 0;
            int cy = l1y && E.Oy || l3yx && E.Ox || l4yx && F.Oy || l6yx && D.Ox ? 5
                : l1y || l3yy && !E.Oz || l4yy && !B.Oy || l6yy && !H.Oz ? 3
                : l3yx ? 1 : l3yy ? 7 : l4yx ? 4 : l4yy ? 6 : l6yx ? 2 : l6yy ? 8 : 0;
            int cz = l1z && E.Oz || l3zx && E.Ow || l4zx && F.Oz || l6zx && D.Ow ? 7
                : l1z || l3zy && !E.Oy || l4zy && !H.Oz || l6zy && !B.Oy ? 3
                : l3zx ? 1 : l3zy ? 5 : l4zx ? 4 : l4zy ? 8 : l6zx ? 2 : l6zy ? 6 : 0;
            int cw = l1w && E.Ow || l3wx && E.Oz || l4wx && D.Ow || l6wx && F.Oz ? 7
                : l1w || l3wy && !E.Ox || l4wy && !H.Ow || l6wy && !B.Ox ? 1
                : l3wx ? 3 : l3wy ? 5 : l4wx ? 2 : l4wy ? 8 : l6wx ? 4 : l6wy ? 6 : 0;

            int mx = l2xx && E.Ox || l2xy && E.Oy || l5xx && D.Ox || l5xy && F.Oy ? 5
                : l2xx ? 1 : l2xy ? 3 : l5xx ? 2 : l5xy ? 4
                : E.Cx && D.Cz && E.Cy && F.Cw ? (E.Ox ? E.Oy ? 5 : 3 : 1) : 0;
            int my = l2yx && !E.Oy || l2yy && !E.Oz || l5yx && !B.Oy || l5yy && !H.Oz ? 3
                : l2yx ? 5 : l2yy ? 7 : l5yx ? 6 : l5yy ? 8
                : E.Cy && B.Cw && E.Cz && H.Cx ? (!E.Oy ? !E.Oz ? 3 : 7 : 5) : 0;
            int mz = l2zx && E.Ow || l2zy && E.Oz || l5zx && D.Ow || l5zy && F.Oz ? 7
                : l2zx ? 1 : l2zy ? 3 : l5zx ? 2 : l5zy ? 4
                : E.Cz && F.Cx && E.Cw && D.Cy ? (E.Oz ? E.Ow ? 7 : 1 : 3) : 0;
            int mw = l2wx && !E.Ox || l2wy && !E.Ow || l5wx && !B.Ox || l5wy && !H.Ow ? 1
                : l2wx ? 5 : l2wy ? 7 : l5wx ? 6 : l5wy ? 8
                : E.Cw && H.Cy && E.Cx && B.Cz ? (!E.Ow ? !E.Ox ? 1 : 5 : 7) : 0;

            // stored in the order the output reads them: top row, sides, bottom row
            tags[y * width + x] = (uint)(cx | mx << 4 | cy << 8 | mw << 12 | my << 16 | cw << 20 | mz << 24 | cz << 28);
        }
    }

    // ---- pass 4: write the three-by-three block for each pixel ----

    private static readonly (int X, int Y)[] Offsets =
        [(0, 0), (-1, 0), (-2, 0), (1, 0), (2, 0), (0, -1), (0, -2), (0, 1), (0, 2)];

    private void Output(int y, uint[] target)
    {
        int row = width * Factor;
        for (int x = 0; x < width; x++)
        {
            uint tag = tags[y * width + x], middle = source[y * width + x];
            int at = y * Factor * row + x * Factor;
            for (int cell = 0, next = 0; cell < 9; cell++)
            {
                uint colour = middle;
                if (cell != 4)
                {
                    var (dx, dy) = Offsets[tag >> next * 4 & 15];
                    next++;
                    colour = source[At(x + dx, y + dy)];
                }
                target[at + cell / 3 * row + cell % 3] = colour;
            }
        }
    }
}
