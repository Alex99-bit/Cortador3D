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

    private static V2 Decode(long key)
    {
        int x2 = (int)(key >> 32) - 1_000_000;
        int y2 = (int)(key & 0xffffffff) - 1_000_000;
        return new V2(x2 / 2.0, y2 / 2.0);
    }
}
