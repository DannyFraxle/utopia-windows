using System.Drawing.Drawing2D;

namespace Utopia.Effects;

/// <summary>Crackling lines of electricity between flux pods, shown with the power range.</summary>
internal static class PowerArcs
{
    /// <summary>
    /// Which pods to join: the shortest set of links joining every group of pods that are within power
    /// range of one another (twelve cells each way).
    /// </summary>
    public static List<(int From, int To)> Links(IReadOnlyList<(int Column, int Row)> pods)
    {
        var pairs = new List<(int Length, int From, int To)>();
        for (int a = 0; a < pods.Count; a++)
            for (int b = a + 1; b < pods.Count; b++)
            {
                int across = pods[b].Column - pods[a].Column, down = pods[b].Row - pods[a].Row;
                if (Math.Abs(across) <= 12 && Math.Abs(down) <= 12) pairs.Add((across * across + down * down, a, b));
            }

        var group = Enumerable.Range(0, pods.Count).ToArray();
        int Root(int i) => group[i] == i ? i : group[i] = Root(group[i]);

        var links = new List<(int, int)>();
        foreach (var (_, from, to) in pairs.OrderBy(p => p.Length))
        {
            if (Root(from) == Root(to)) continue;
            group[Root(from)] = Root(to);
            links.Add((from, to));
        }
        return links;
    }

    /// <summary>Draws the links between points of the window; zoom sizes them, time animates them.</summary>
    public static void Draw(Graphics g, IReadOnlyList<PointF> pods, IEnumerable<(int From, int To)> links, float zoom, double time)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float k = Math.Clamp(zoom, 0.6f, 4);
        using var glow = new Pen(Color.FromArgb(70, 90, 170, 255), 4 * k) { LineJoin = LineJoin.Round };
        using var bolt = new Pen(Color.FromArgb(220, 150, 225, 255), 1.4f * k) { LineJoin = LineJoin.Round };
        using var core = new Pen(Color.White, Math.Max(1, 0.5f * k));
        using var spark = new SolidBrush(Color.FromArgb(200, 225, 245, 255));

        int frame = (int)(time * 14);                           // the bolt jumps to a new shape this often
        int number = 0;
        foreach (var (from, to) in links)
        {
            PointF a = pods[from], b = pods[to];
            float dx = b.X - a.X, dy = b.Y - a.Y, length = MathF.Sqrt(dx * dx + dy * dy);
            number++;
            if (length < 1) continue;
            var random = new Random(unchecked(frame * 7919 + number * 104729));
            int pieces = Math.Clamp((int)(length / (7 * k)), 4, 60);
            var path = new PointF[pieces + 1];
            for (int i = 0; i <= pieces; i++)
            {
                float t = (float)i / pieces;
                // Jagged in the middle, fixed at the pods.
                float off = (random.NextSingle() - 0.5f) * 7 * k * MathF.Sin(t * MathF.PI);
                path[i] = new PointF(a.X + dx * t - dy / length * off, a.Y + dy * t + dx / length * off);
            }
            g.DrawLines(glow, path);
            g.DrawLines(bolt, path);
            g.DrawLines(core, path);

            // A bead of charge running along it.
            float at = (float)(time * 0.6 + number * 0.37) % 1 * pieces;
            int piece = Math.Min((int)at, pieces - 1);
            PointF p = path[piece], q = path[piece + 1];
            float f = at - piece, r = 1.8f * k;
            g.FillEllipse(spark, p.X + (q.X - p.X) * f - r, p.Y + (q.Y - p.Y) * f - r, 2 * r, 2 * r);
        }

        // Each pod that is joined to another glows a little, flickering.
        float pulse = 2.2f * k * (1 + 0.25f * MathF.Sin((float)time * 9));
        foreach (int i in links.SelectMany(l => new[] { l.From, l.To }).Distinct())
            g.FillEllipse(spark, pods[i].X - pulse, pods[i].Y - pulse, 2 * pulse, 2 * pulse);
        g.SmoothingMode = smoothing;
    }
}
