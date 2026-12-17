using Cortador3D.Models;

namespace Cortador3D.Services;

/// <summary>Marching-squares contour extraction: follows pixel boundaries at sub-pixel precision and links closed loops.</summary>
public static class ContourTracer
{
    private static long Key(int x2, int y2) => ((long)(x2 + 1_000_000) << 32) | (uint)(y2 + 1_000_000);

    public static List<List<V2>> Trace(bool[] mask, int w, int h)
    {
        // Padded grid of foreground values.
        int pw = w + 2, ph = h + 2;
        var g = new bool[pw * ph];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                g[(y + 1) * pw + (x + 1)] = mask[y * w + x];

        var adj = new Dictionary<long, List<long>>();
        void AddEdge(long a, long b)
        {
            if (!adj.TryGetValue(a, out var la)) { la = new List<long>(2); adj[a] = la; }
            if (!adj.TryGetValue(b, out var lb)) { lb = new List<long>(2); adj[b] = lb; }
            la.Add(b); lb.Add(a);
        }

        // Crossing-point keys use doubled coordinates relative to original pixel centres.
        for (int cy = 0; cy < ph - 1; cy++)
        {
            int row = cy * pw, nextRow = (cy + 1) * pw;
            for (int cx = 0; cx < pw - 1; cx++)
            {
                bool tl = g[row + cx], tr = g[row + cx + 1], br = g[nextRow + cx + 1], bl = g[nextRow + cx];
                int c = (tl ? 1 : 0) | (tr ? 2 : 0) | (br ? 4 : 0) | (bl ? 8 : 0);
                if (c == 0 || c == 15) continue;

                // Coordinates in original pixel-centre space, multiplied by 2.
                // top = (cx - 0.5, cy - 1), right = (cx, cy - 0.5), bottom = (cx - 0.5, cy), left = (cx - 1, cy - 0.5)
                long top = Key(2 * cx - 1, 2 * cy - 2);
                long right = Key(2 * cx, 2 * cy - 1);
                long bottom = Key(2 * cx - 1, 2 * cy);
                long left = Key(2 * cx - 2, 2 * cy - 1);

                switch (c)
                {
                    case 1: AddEdge(left, top); break;
                    case 2: AddEdge(top, right); break;
                    case 3: AddEdge(left, right); break;
                    case 4: AddEdge(right, bottom); break;
                    case 5: // TL + BR: connect through the cell centre, cutting off the two background corners
                        AddEdge(top, right);
                        AddEdge(left, bottom);
                        break;
                    case 6: AddEdge(top, bottom); break;
                    case 7: AddEdge(left, bottom); break;
                    case 8: AddEdge(left, bottom); break;
                    case 9: AddEdge(top, bottom); break;
                    case 10: // TR + BL
                        AddEdge(left, top);
                        AddEdge(right, bottom);
                        break;
                    case 11: AddEdge(right, bottom); break;
                    case 12: AddEdge(left, right); break;
                    case 13: AddEdge(top, right); break;
                    case 14: AddEdge(left, top); break;
                }
            }
        }

        var visited = new HashSet<(long, long)>();
        var loops = new List<List<V2>>();
        foreach (var start in adj.Keys)
        {
            foreach (var first in adj[start])
            {
                if (visited.Contains(EdgePair(start, first))) continue;
                var chain = new List<long>();
                long prev = start, cur = first;
                visited.Add(EdgePair(prev, cur));
                chain.Add(prev);
                int guard = 0;
                while (guard++ < 5_000_000)
                {
                    chain.Add(cur);
                    if (cur == start) break;
                    long next = long.MinValue;
                    foreach (var nb in adj[cur])
                    {
                        if (visited.Contains(EdgePair(cur, nb))) continue;
                        next = nb; break;
                    }
                    if (next == long.MinValue) break;
                    visited.Add(EdgePair(cur, next));
                    prev = cur; cur = next;
                }
                // Closed loops have chain[0] == chain[^1].
                if (chain.Count >= 4 && chain[0] == chain[^1])
                {
                    var pts = new List<V2>(chain.Count - 1);
                    for (int i = 0; i < chain.Count - 1; i++) pts.Add(Decode(chain[i]));
                    if (pts.Count >= 3) loops.Add(pts);
                }
            }
        }
        return loops;
    }

    private static (long, long) EdgePair(long a, long b) => a < b ? (a, b) : (b, a);

    // ------------------------------------------------------------------ soft-field sub-pixel tracing

    private static long EdgeKey(int x, int y, bool horizontal)
    {
        // x,y are grid coordinates (already small positive ints), low bit encodes orientation.
        return ((long)y << 32) | (uint)((x << 1) | (horizontal ? 0 : 1));
    }

    private static (int X, int Y, bool Horizontal) DecodeEdge(long key)
    {
        int y = (int)(key >> 32);
        uint low = (uint)(key & 0xffffffff);
        return ((int)(low >> 1), y, (low & 1) == 0);
    }

    /// <summary>
    /// Traces closed contours at sub-pixel precision on a smooth scalar field (0..1 coverage)
    /// using marching squares with linear interpolation. The field is built by lightly blurring
    /// the binary mask, which removes pixel staircases while keeping corners crisp enough to be
    /// detected and protected by <see cref="ContourOps"/>.
    /// </summary>
    public static List<List<V2>> TraceSoft(bool[] mask, int w, int h, double iso = 0.5)
    {
        int pw = w + 2, ph = h + 2;
        int n = pw * ph;
        var raw = new double[n];
        for (int y = 0; y < h; y++)
        {
            int srcRow = y * w, dstRow = (y + 1) * pw + 1;
            for (int x = 0; x < w; x++)
                raw[dstRow + x] = mask[srcRow + x] ? 1.0 : 0.0;
        }

        // Separable [1,2,1]/4 blur applied a few times (sigma ~1.2 px): removes pixel staircases
        // without eating real small features. Corners are then detected/protected by ContourOps.
        var field = raw;
        var tmp = new double[n];
        for (int pass = 0; pass < 3; pass++)
        {
            for (int y = 0; y < ph; y++)
            {
                int row = y * pw;
                for (int x = 0; x < pw; x++)
                {
                    double l = field[row + Math.Max(0, x - 1)];
                    double c = field[row + x];
                    double r = field[row + Math.Min(pw - 1, x + 1)];
                    tmp[row + x] = (l + 2 * c + r) * 0.25;
                }
            }
            var next = new double[n];
            for (int y = 0; y < ph; y++)
            {
                int up = Math.Max(0, y - 1) * pw;
                int row = y * pw;
                int dn = Math.Min(ph - 1, y + 1) * pw;
                for (int x = 0; x < pw; x++)
                    next[row + x] = (tmp[up + x] + 2 * tmp[row + x] + tmp[dn + x]) * 0.25;
            }
            field = next;
        }

        double Value(int x, int y) => field[y * pw + x];

        V2 EdgePoint(long key)
        {
            var (ex, ey, horizontal) = DecodeEdge(key);
            if (horizontal)
            {
                double a = Value(ex, ey), b = Value(ex + 1, ey);
                double t = Math.Abs(b - a) < 1e-12 ? 0.5 : Math.Clamp((iso - a) / (b - a), 0.0, 1.0);
                return new V2(ex + t - 1.0, ey - 1.0);
            }
            else
            {
                double a = Value(ex, ey), b = Value(ex, ey + 1);
                double t = Math.Abs(b - a) < 1e-12 ? 0.5 : Math.Clamp((iso - a) / (b - a), 0.0, 1.0);
                return new V2(ex - 1.0, ey + t - 1.0);
            }
        }

        var adj = new Dictionary<long, List<long>>();
        void AddEdge(long a, long b)
        {
            if (!adj.TryGetValue(a, out var la)) { la = new List<long>(2); adj[a] = la; }
            if (!adj.TryGetValue(b, out var lb)) { lb = new List<long>(2); adj[b] = lb; }
            la.Add(b); lb.Add(a);
        }

        for (int y = 0; y < ph - 1; y++)
        {
            for (int x = 0; x < pw - 1; x++)
            {
                bool tl = Value(x, y) >= iso;
                bool tr = Value(x + 1, y) >= iso;
                bool br = Value(x + 1, y + 1) >= iso;
                bool bl = Value(x, y + 1) >= iso;
                int c = (tl ? 1 : 0) | (tr ? 2 : 0) | (br ? 4 : 0) | (bl ? 8 : 0);
                if (c == 0 || c == 15) continue;

                long top = EdgeKey(x, y, true);
                long right = EdgeKey(x + 1, y, false);
                long bottom = EdgeKey(x, y + 1, true);
                long left = EdgeKey(x, y, false);

                switch (c)
                {
                    case 1: AddEdge(left, top); break;
                    case 2: AddEdge(top, right); break;
                    case 3: AddEdge(left, right); break;
                    case 4: AddEdge(right, bottom); break;
                    case 5: AddEdge(top, right); AddEdge(left, bottom); break;
                    case 6: AddEdge(top, bottom); break;
                    case 7: AddEdge(left, bottom); break;
                    case 8: AddEdge(left, bottom); break;
                    case 9: AddEdge(top, bottom); break;
                    case 10: AddEdge(left, top); AddEdge(right, bottom); break;
                    case 11: AddEdge(right, bottom); break;
                    case 12: AddEdge(left, right); break;
                    case 13: AddEdge(top, right); break;
                    case 14: AddEdge(left, top); break;
                }
            }
        }

        var visited = new HashSet<(long, long)>();
        var loops = new List<List<V2>>();
        foreach (var start in adj.Keys)
        {
            foreach (var first in adj[start])
            {
                if (visited.Contains(EdgePair(start, first))) continue;
                var chain = new List<long>();
                long prev = start, cur = first;
                visited.Add(EdgePair(prev, cur));
                chain.Add(prev);
                int guard = 0;
                while (guard++ < 5_000_000)
                {
                    chain.Add(cur);
                    if (cur == start) break;
                    long next = long.MinValue;
                    foreach (var nb in adj[cur])
                    {
                        if (visited.Contains(EdgePair(cur, nb))) continue;
                        next = nb; break;
                    }
                    if (next == long.MinValue) break;
                    visited.Add(EdgePair(cur, next));
                    prev = cur; cur = next;
                }
                if (chain.Count >= 4 && chain[0] == chain[^1])
                {
                    var pts = new List<V2>(chain.Count - 1);
                    for (int i = 0; i < chain.Count - 1; i++) pts.Add(EdgePoint(chain[i]));
                    if (pts.Count >= 3) loops.Add(pts);
                }
            }
        }
        return loops;
    }

    private static V2 Decode(long key)
    {
        int x2 = (int)(key >> 32) - 1_000_000;
        int y2 = (int)(key & 0xffffffff) - 1_000_000;
        return new V2(x2 / 2.0, y2 / 2.0);
    }
}
