using Cortador3D.Models;

namespace Cortador3D.Services;

/// <summary>Binary image operations used for silhouette and detail extraction.</summary>
public static class MaskOps
{
    public static bool[] ClearBorder(bool[] mask, int w, int h, int border = 1)
    {
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (x < border || y < border || x >= w - border || y >= h - border)
                    mask[y * w + x] = false;
        return mask;
    }

    public static int OtsuThreshold(IReadOnlyList<byte> values)
    {
        var hist = new int[256];
        foreach (var v in values) hist[v]++;
        return OtsuFromHistogram(hist, 256);
    }

    public static int OtsuThreshold(IReadOnlyList<double> values, double maxValue)
    {
        const int bins = 256;
        var hist = new int[bins];
        foreach (var v in values)
        {
            int b = (int)Math.Round(Math.Clamp(v / maxValue, 0, 1) * (bins - 1));
            hist[b]++;
        }
        return OtsuFromHistogram(hist, bins);
    }

    public static int OtsuFromHistogram(int[] hist, int bins)
    {
        long total = 0; double sumAll = 0;
        for (int i = 0; i < bins; i++) { total += hist[i]; sumAll += (double)i * hist[i]; }
        if (total == 0) return bins / 2;
        long wB = 0; double sumB = 0, bestVar = -1; int best = bins / 2;
        for (int t = 0; t < bins; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            long wF = total - wB;
            if (wF == 0) break;
            sumB += (double)t * hist[t];
            double mB = sumB / wB, mF = (sumAll - sumB) / wF;
            double between = (double)wB * wF * (mB - mF) * (mB - mF);
            if (between > bestVar) { bestVar = between; best = t; }
        }
        return best;
    }

    public static bool[] Dilate(bool[] src, int w, int h, int radius)
    {
        if (radius <= 0) return (bool[])src.Clone();
        var tmp = new bool[w * h];
        var dst = new bool[w * h];
        int win = 2 * radius + 1;
        // horizontal OR
        for (int y = 0; y < h; y++)
        {
            int row = y * w; int count = 0;
            for (int x = 0; x <= radius && x < w; x++) if (src[row + x]) count++;
            for (int x = 0; x < w; x++)
            {
                tmp[row + x] = count > 0;
                int add = x + radius + 1, rem = x - radius;
                if (add < w && src[row + add]) count++;
                if (rem >= 0 && src[row + rem]) count--;
            }
        }
        // vertical OR
        for (int x = 0; x < w; x++)
        {
            int count = 0;
            for (int y = 0; y <= radius && y < h; y++) if (tmp[y * w + x]) count++;
            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = count > 0;
                int add = y + radius + 1, rem = y - radius;
                if (add < h && tmp[add * w + x]) count++;
                if (rem >= 0 && tmp[rem * w + x]) count--;
            }
        }
        return dst;
    }

    public static bool[] Erode(bool[] src, int w, int h, int radius)
    {
        if (radius <= 0) return (bool[])src.Clone();
        var tmp = new bool[w * h];
        var dst = new bool[w * h];
        int win = 2 * radius + 1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w; int count = 0;
            for (int x = 0; x <= radius && x < w; x++) if (src[row + x]) count++;
            for (int x = 0; x < w; x++)
            {
                // Pixels outside the image count as background, so shapes near the edge erode safely.
                int total = win;
                int valid = 1;
                for (int k = Math.Max(0, x - radius); k <= Math.Min(w - 1, x + radius); k++) valid++;
                tmp[row + x] = count >= win && count == win; // count==win guarantees every position in the window is foreground and inside
                int add = x + radius + 1, rem = x - radius;
                if (add < w && src[row + add]) count++;
                if (rem >= 0 && src[row + rem]) count--;
            }
        }
        for (int x = 0; x < w; x++)
        {
            int count = 0;
            for (int y = 0; y <= radius && y < h; y++) if (tmp[y * w + x]) count++;
            for (int y = 0; y < h; y++)
            {
                dst[y * w + x] = count == win;
                int add = y + radius + 1, rem = y - radius;
                if (add < h && tmp[add * w + x]) count++;
                if (rem >= 0 && tmp[rem * w + x]) count--;
            }
        }
        return dst;
    }

    public static void OpenClose(bool[] mask, int w, int h, int radius)
    {
        if (radius <= 0) return;
        // Opening removes specks, closing fills tiny gaps.
        var opened = Dilate(Erode(mask, w, h, radius), w, h, radius);
        var closed = Erode(Dilate(opened, w, h, radius), w, h, radius);
        Array.Copy(closed, mask, mask.Length);
    }

    public static bool[] FillHoles(bool[] mask, int w, int h)
    {
        var result = (bool[])mask.Clone();
        var seen = new bool[w * h];
        var stack = new Stack<int>();
        void Push(int x, int y)
        {
            int i = y * w + x;
            if (!seen[i] && !result[i]) { seen[i] = true; stack.Push(i); }
        }
        for (int x = 0; x < w; x++) { Push(x, 0); Push(x, h - 1); }
        for (int y = 0; y < h; y++) { Push(0, y); Push(w - 1, y); }
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            int x = i % w, y = i / w;
            if (x > 0) Push(x - 1, y);
            if (x < w - 1) Push(x + 1, y);
            if (y > 0) Push(x, y - 1);
            if (y < h - 1) Push(x, y + 1);
        }
        for (int i = 0; i < result.Length; i++)
            if (!result[i] && !seen[i]) result[i] = true;
        return result;
    }

    public static List<int> ComponentAreas(bool[] mask, int w, int h, bool eightConnected = true)
    {
        var labels = new int[w * h];
        var areas = new List<int>();
        var stack = new Stack<int>();
        int label = 0;
        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i] || labels[i] != 0) continue;
            label++;
            int area = 0;
            labels[i] = label; stack.Push(i);
            while (stack.Count > 0)
            {
                int cur = stack.Pop(); area++;
                int x = cur % w, y = cur / w;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    if (!eightConnected && dx != 0 && dy != 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int ni = ny * w + nx;
                    if (mask[ni] && labels[ni] == 0) { labels[ni] = label; stack.Push(ni); }
                }
            }
            areas.Add(area);
        }
        return areas;
    }

    public static void RemoveSmallComponents(bool[] mask, int w, int h, int minAreaPx)
    {
        if (minAreaPx <= 1) return;
        var labels = new int[w * h];
        var stack = new Stack<int>();
        int label = 0;
        var components = new List<(int Label, int Area, int Seed)>();
        for (int i = 0; i < mask.Length; i++)
        {
            if (!mask[i] || labels[i] != 0) continue;
            label++;
            int area = 0; labels[i] = label; stack.Push(i);
            while (stack.Count > 0)
            {
                int cur = stack.Pop(); area++;
                int x = cur % w, y = cur / w;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                    int ni = ny * w + nx;
                    if (mask[ni] && labels[ni] == 0) { labels[ni] = label; stack.Push(ni); }
                }
            }
            components.Add((label, area, i));
        }
        foreach (var (lab, area, _) in components)
        {
            if (area >= minAreaPx) continue;
            for (int i = 0; i < labels.Length; i++) if (labels[i] == lab) mask[i] = false;
        }
    }

    public static double[] SobelMagnitude(double[] lum, int w, int h)
    {
        var mag = new double[w * h];
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                double tl = lum[i - w - 1], tc = lum[i - w], tr = lum[i - w + 1];
                double ml = lum[i - 1], mr = lum[i + 1];
                double bl = lum[i + w - 1], bc = lum[i + w], br = lum[i + w + 1];
                double gx = -tl + tr - 2 * ml + 2 * mr - bl + br;
                double gy = -tl - 2 * tc - tr + bl + 2 * bc + br;
                mag[i] = Math.Sqrt(gx * gx + gy * gy) * 0.25; // 0..~360
            }
        }
        return mag;
    }

    // ---------- Skeletonization (Zhang-Suen) ----------
    public static bool[] Skeletonize(bool[] src, int w, int h, int maxIterations = 120)
    {
        var sk = (bool[])src.Clone();
        ClearBorder(sk, w, h, 1);
        var toRemove = new List<int>(1024);
        for (int iter = 0; iter < maxIterations; iter++)
        {
            bool any = false;
            for (int step = 0; step < 2; step++)
            {
                toRemove.Clear();
                for (int y = 1; y < h - 1; y++)
                {
                    int row = y * w;
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = row + x;
                        if (!sk[i]) continue;
                        bool p2 = sk[i - w], p3 = sk[i - w + 1], p4 = sk[i + 1], p5 = sk[i + w + 1];
                        bool p6 = sk[i + w], p7 = sk[i + w - 1], p8 = sk[i - 1], p9 = sk[i - w - 1];
                        int b = (p2 ? 1 : 0) + (p3 ? 1 : 0) + (p4 ? 1 : 0) + (p5 ? 1 : 0) + (p6 ? 1 : 0) + (p7 ? 1 : 0) + (p8 ? 1 : 0) + (p9 ? 1 : 0);
                        if (b < 2 || b > 6) continue;
                        int a = 0;
                        if (!p2 && p3) a++; if (!p3 && p4) a++; if (!p4 && p5) a++; if (!p5 && p6) a++;
                        if (!p6 && p7) a++; if (!p7 && p8) a++; if (!p8 && p9) a++; if (!p9 && p2) a++;
                        if (a != 1) continue;
                        bool c1, c2;
                        if (step == 0)
                        {
                            c1 = !(p2 && p4 && p6);
                            c2 = !(p4 && p6 && p8);
                        }
                        else
                        {
                            c1 = !(p2 && p4 && p8);
                            c2 = !(p2 && p6 && p8);
                        }
                        if (c1 && c2) toRemove.Add(i);
                    }
                }
                if (toRemove.Count > 0)
                {
                    any = true;
                    foreach (int i in toRemove) sk[i] = false;
                }
            }
            if (!any) break;
        }
        return sk;
    }

    private static readonly (int dx, int dy)[] Neigh8 = { (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) };

    /// <summary>Traces a 1-pixel-wide skeleton into polylines (pixel-centre coordinates).</summary>
    public static List<List<V2>> TraceSkeleton(bool[] sk, int w, int h, int minPixels = 3)
    {
        var result = new List<List<V2>>();
        var degree = new int[w * h];
        for (int y = 1; y < h - 1; y++)
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (!sk[i]) continue;
                int deg = 0;
                foreach (var (dx, dy) in Neigh8)
                    if (sk[i + dy * w + dx]) deg++;
                degree[i] = deg;
            }

        var visited = new HashSet<long>();
        long EdgeKey(int a, int b) => a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;

        int NextUnvisitedNeighbor(int cur, int prev)
        {
            int cx = cur % w, cy = cur / w;
            foreach (var (dx, dy) in Neigh8)
            {
                int nx = cx + dx, ny = cy + dy;
                if (nx < 1 || ny < 1 || nx >= w - 1 || ny >= h - 1) continue;
                int ni = ny * w + nx;
                if (ni == prev || !sk[ni]) continue;
                if (visited.Contains(EdgeKey(cur, ni))) continue;
                return ni;
            }
            return -1;
        }

        void TraceFrom(int start, int first)
        {
            var path = new List<int> { start, first };
            visited.Add(EdgeKey(start, first));
            int prev = start, cur = first;
            int guard = 0;
            while (guard++ < 1_000_000)
            {
                if (degree[cur] != 2) break;
                int nx = NextUnvisitedNeighbor(cur, prev);
                if (nx < 0) break;
                visited.Add(EdgeKey(cur, nx));
                path.Add(nx);
                prev = cur; cur = nx;
                if (nx == start) break;
            }
            if (path.Count >= minPixels) EmitPath(path);
        }

        void EmitPath(List<int> path)
        {
            var pts = new List<V2>(path.Count);
            foreach (int idx in path) pts.Add(new V2(idx % w + 0.5, idx / w + 0.5));
            result.Add(pts);
        }

        // 1) paths starting at nodes (endpoints and junctions)
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (!sk[i] || degree[i] == 2) continue;
                foreach (var (dx, dy) in Neigh8)
                {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 1 || ny < 1 || nx >= w - 1 || ny >= h - 1) continue;
                    int ni = ny * w + nx;
                    if (!sk[ni] || visited.Contains(EdgeKey(i, ni))) continue;
                    TraceFrom(i, ni);
                }
            }
        }
        // 2) remaining pure cycles
        for (int y = 1; y < h - 1; y++)
        {
            for (int x = 1; x < w - 1; x++)
            {
                int i = y * w + x;
                if (!sk[i] || degree[i] != 2) continue;
                int cx = x, cy = y;
                foreach (var (dx, dy) in Neigh8)
                {
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 1 || ny < 1 || nx >= w - 1 || ny >= h - 1) continue;
                    int ni = ny * w + nx;
                    if (!sk[ni] || visited.Contains(EdgeKey(i, ni))) continue;
                    var cycle = new List<int> { i };
                    visited.Add(EdgeKey(i, ni));
                    int prev = i, cur = ni; int guard = 0;
                    while (guard++ < 1_000_000 && cur != i)
                    {
                        cycle.Add(cur);
                        int next = NextUnvisitedNeighbor(cur, prev);
                        if (next < 0) break;
                        visited.Add(EdgeKey(cur, next));
                        prev = cur; cur = next;
                    }
                    if (cycle.Count >= minPixels)
                    {
                        cycle.Add(i); // closed polyline
                        EmitPath(cycle);
                    }
                    break; // neighbors of i are now all visited
                }
            }
        }
        return result;
    }
}
