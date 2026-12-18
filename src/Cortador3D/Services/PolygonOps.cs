using Cortador3D.Models;

namespace Cortador3D.Services;

public static class PolygonOps
{
    public static double SignedArea(IReadOnlyList<V2> p)
    {
        double a = 0;
        int n = p.Count;
        for (int i = 0; i < n; i++)
        {
            var u = p[i];
            var v = p[(i + 1) % n];
            a += u.X * v.Y - v.X * u.Y;
        }
        return a * 0.5;
    }

    public static double Perimeter(IReadOnlyList<V2> p)
    {
        double l = 0;
        for (int i = 0; i < p.Count; i++) l += (p[(i + 1) % p.Count] - p[i]).Length;
        return l;
    }

    public static V2 Centroid(IReadOnlyList<V2> p)
    {
        double a = 0, cx = 0, cy = 0;
        int n = p.Count;
        for (int i = 0; i < n; i++)
        {
            var u = p[i]; var v = p[(i + 1) % n];
            double cr = u.X * v.Y - v.X * u.Y;
            a += cr; cx += (u.X + v.X) * cr; cy += (u.Y + v.Y) * cr;
        }
        return Math.Abs(a) > 1e-12 ? new V2(cx / (3 * a), cy / (3 * a)) : (n > 0 ? p[0] : new V2(0, 0));
    }

    public static (V2 Min, V2 Max) Bounds(IEnumerable<V2> points)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var p in points)
        {
            any = true;
            if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X;
            if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
        }
        return any ? (new V2(minX, minY), new V2(maxX, maxY)) : (new V2(0, 0), new V2(0, 0));
    }

    public static bool PointInPolygon(V2 pt, IReadOnlyList<V2> poly)
    {
        bool inside = false;
        int n = poly.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var pi = poly[i]; var pj = poly[j];
            if (((pi.Y > pt.Y) != (pj.Y > pt.Y)) &&
                (pt.X < (pj.X - pi.X) * (pt.Y - pi.Y) / (pj.Y - pi.Y) + pi.X))
                inside = !inside;
        }
        return inside;
    }

    public static List<V2> ChaikinClosed(IReadOnlyList<V2> p, int iterations)
    {
        var cur = new List<V2>(p);
        for (int it = 0; it < iterations && cur.Count >= 3; it++)
        {
            var next = new List<V2>(cur.Count * 2);
            int n = cur.Count;
            for (int i = 0; i < n; i++)
            {
                var a = cur[i]; var b = cur[(i + 1) % n];
                next.Add(a * 0.75 + b * 0.25);
                next.Add(a * 0.25 + b * 0.75);
            }
            cur = next;
        }
        return cur;
    }

    public static List<V2> ChaikinOpen(IReadOnlyList<V2> p, int iterations)
    {
        var cur = new List<V2>(p);
        for (int it = 0; it < iterations && cur.Count >= 3; it++)
        {
            var next = new List<V2> { cur[0] };
            for (int i = 0; i < cur.Count - 1; i++)
            {
                var a = cur[i]; var b = cur[i + 1];
                next.Add(a * 0.75 + b * 0.25);
                next.Add(a * 0.25 + b * 0.75);
            }
            next.Add(cur[^1]);
            cur = next;
        }
        return cur;
    }

    public static List<V2> SimplifyOpen(IReadOnlyList<V2> points, double epsilon)
    {
        if (points.Count < 3 || epsilon <= 0) return new List<V2>(points);
        var keep = new bool[points.Count];
        keep[0] = keep[^1] = true;
        var stack = new Stack<(int, int)>();
        stack.Push((0, points.Count - 1));
        while (stack.Count > 0)
        {
            var (a, b) = stack.Pop();
            double maxD = 0; int index = -1;
            var pa = points[a]; var pb = points[b];
            for (int i = a + 1; i < b; i++)
            {
                double d = PointSegmentDistance(points[i], pa, pb);
                if (d > maxD) { maxD = d; index = i; }
            }
            if (maxD > epsilon && index > 0)
            {
                keep[index] = true;
                stack.Push((a, index));
                stack.Push((index, b));
            }
        }
        var result = new List<V2>();
        for (int i = 0; i < points.Count; i++) if (keep[i]) result.Add(points[i]);
        return result;
    }

    public static List<V2> SimplifyClosed(IReadOnlyList<V2> points, double epsilon)
    {
        var clean = RemoveConsecutiveDuplicates(points, true);
        if (clean.Count < 4 || epsilon <= 0) return clean;
        // Split the ring at two distant vertices so open RDP can be applied.
        int far = 0; double maxD = -1;
        for (int i = 1; i < clean.Count; i++)
        {
            double d = (clean[i] - clean[0]).LengthSq;
            if (d > maxD) { maxD = d; far = i; }
        }
        var first = new List<V2>();
        for (int i = 0; i <= far; i++) first.Add(clean[i]);
        var second = new List<V2>();
        for (int i = far; i < clean.Count; i++) second.Add(clean[i]);
        second.Add(clean[0]);
        var a = SimplifyOpen(first, epsilon);
        var b = SimplifyOpen(second, epsilon);
        var res = new List<V2>(a);
        for (int i = 1; i < b.Count - 1; i++) res.Add(b[i]); // skip shared split vertex and closing duplicate
        if (res.Count < 3) return clean;
        return RemoveConsecutiveDuplicates(res, true);
    }

    public static List<V2> RemoveConsecutiveDuplicates(IReadOnlyList<V2> pts, bool closed, double eps = 1e-7)
    {
        var res = new List<V2>();
        foreach (var p in pts)
            if (res.Count == 0 || (p - res[^1]).LengthSq > eps * eps) res.Add(p);
        if (closed && res.Count > 1 && (res[0] - res[^1]).LengthSq <= eps * eps) res.RemoveAt(res.Count - 1);
        return res;
    }

    public static List<V2> ResampleClosed(IReadOnlyList<V2> pts, double maxEdgeLen)
    {
        if (pts.Count == 0 || maxEdgeLen <= 0) return new List<V2>(pts);
        var res = new List<V2>();
        int n = pts.Count;
        for (int i = 0; i < n; i++)
        {
            var a = pts[i]; var b = pts[(i + 1) % n];
            double len = (b - a).Length;
            int parts = Math.Max(1, (int)Math.Ceiling(len / maxEdgeLen));
            for (int k = 0; k < parts; k++) res.Add(V2.Lerp(a, b, (double)k / parts));
        }
        return res;
    }

    public static double PointSegmentDistance(V2 p, V2 a, V2 b)
    {
        var ab = b - a;
        double l2 = ab.LengthSq;
        if (l2 < 1e-18) return (p - a).Length;
        double t = Math.Clamp(V2.Dot(p - a, ab) / l2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    public static bool SegmentsIntersect(V2 a, V2 b, V2 c, V2 d)
    {
        static double Orient(V2 p, V2 q, V2 r) => V2.Cross(q - p, r - p);
        double o1 = Orient(a, b, c), o2 = Orient(a, b, d), o3 = Orient(c, d, a), o4 = Orient(c, d, b);
        const double eps = 1e-10;
        if (((o1 > eps && o2 < -eps) || (o1 < -eps && o2 > eps)) &&
            ((o3 > eps && o4 < -eps) || (o3 < -eps && o4 > eps))) return true;
        return false; // strict crossings only; shared vertices / collinear touching are fine
    }

    public static bool IsSimplePolygon(IReadOnlyList<V2> poly, out string reason)
    {
        reason = "";
        int n = poly.Count;
        if (n < 3) { reason = "El contorno tiene menos de 3 puntos."; return false; }
        for (int i = 0; i < n; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % n];
            if ((b - a).LengthSq < 1e-10) { reason = "El contorno contiene puntos duplicados."; return false; }
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue; // adjacent through wrap-around
                if (SegmentsIntersect(a, b, poly[j], poly[(j + 1) % n]))
                {
                    reason = $"El contorno se autointersecta cerca de ({a.X:0.0}, {a.Y:0.0}) mm.";
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>Builds a closed ribbon polygon of a given width around an open centerline (for embossed details).</summary>
    public static List<V2> BuildRibbon(IReadOnlyList<V2> centerline, double width)
    {
        var pts = RemoveConsecutiveDuplicates(centerline, false);
        if (pts.Count < 2) return new List<V2>();
        double hw = width * 0.5;
        int n = pts.Count;
        var left = new V2[n];
        var right = new V2[n];
        var e0 = (pts[1] - pts[0]).Normalized();
        var eN = (pts[n - 1] - pts[n - 2]).Normalized();
        var m0 = RightNormal(e0);
        var mN = RightNormal(eN);
        left[0] = pts[0] - m0 * hw - e0 * hw;
        right[0] = pts[0] + m0 * hw - e0 * hw;
        left[n - 1] = pts[n - 1] - mN * hw + eN * hw;
        right[n - 1] = pts[n - 1] + mN * hw + eN * hw;
        for (int i = 1; i < n - 1; i++)
        {
            var ePrev = (pts[i] - pts[i - 1]).Normalized();
            var eNext = (pts[i + 1] - pts[i]).Normalized();
            var rPrev = RightNormal(ePrev);
            var rNext = RightNormal(eNext);
            var s = rPrev + rNext;
            if (s.LengthSq < 1e-12) s = rNext;
            var m = MiterVector(rPrev, rNext, limit: 2.5);
            left[i] = pts[i] - m * hw;
            right[i] = pts[i] + m * hw;
        }
        var poly = new List<V2>(n * 2);
        poly.AddRange(left);
        for (int i = n - 1; i >= 0; i--) poly.Add(right[i]);
        poly = RemoveConsecutiveDuplicates(poly, true);
        if (SignedArea(poly) < 0) poly.Reverse();
        return poly;
    }

    public static V2 RightNormal(V2 edge) => new(edge.Y, -edge.X);

    /// <summary>Miter vector M such that dot(M, r1)=dot(M, r2)=1. Clamped to a maximum length.</summary>
    public static V2 MiterVector(V2 r1, V2 r2, double limit = 4.0)
    {
        var s = r1 + r2;
        if (s.LengthSq < 1e-12) return r2;
        double denom = V2.Dot(s, r2);
        if (Math.Abs(denom) < 1e-9) return r2;
        var m = s / denom;
        double len = m.Length;
        if (len > limit) m *= limit / len;
        return m;
    }

    public static V2 Rotate(V2 p, double radians)
    {
        double c = Math.Cos(radians), s = Math.Sin(radians);
        return new V2(p.X * c - p.Y * s, p.X * s + p.Y * c);
    }

    public static double DistanceSqPointToPolyline(V2 p, IReadOnlyList<V2> line)
    {
        double best = double.MaxValue;
        for (int i = 0; i < line.Count - 1; i++)
        {
            double d = PointSegmentDistance(p, line[i], line[i + 1]);
            if (d * d < best) best = d * d;
        }
        return best;
    }

    /// <summary>Marks loops as holes by containment parity (odd depth = hole).</summary>
    public static void ClassifyContainment(IReadOnlyList<Loop2> loops)
    {
        for (int i = 0; i < loops.Count; i++)
        {
            int depth = 0;
            for (int j = 0; j < loops.Count; j++)
            {
                if (i != j && PointInPolygon(loops[i].Points[0], loops[j].Points)) depth++;
            }
            loops[i].IsHole = depth % 2 == 1;
        }
    }

    /// <summary>Assigns each hole to the smallest-area outer loop that contains it.</summary>
    public static void RecomputeParents(IReadOnlyList<Loop2> loops)
    {
        for (int i = 0; i < loops.Count; i++)
        {
            if (!loops[i].IsHole) { loops[i].ParentOuter = -1; continue; }
            int best = -1;
            double bestArea = double.MaxValue;
            for (int j = 0; j < loops.Count; j++)
            {
                if (i == j || loops[j].IsHole || loops[j].Points.Count < 3) continue;
                double area = Math.Abs(loops[j].Area);
                if (area < bestArea && PointInPolygon(loops[i].Points[0], loops[j].Points))
                {
                    best = j;
                    bestArea = area;
                }
            }
            loops[i].ParentOuter = best;
        }
    }

    /// <summary>Drops tiny loops, optional loose islands and orphan holes, keeping parents consistent.</summary>
    public static List<Loop2> FilterLoops(List<Loop2> loops, double minAreaMm2, bool keepLargestOnly, out int dropped)
    {
        double minArea = Math.Max(0, minAreaMm2);
        dropped = 0;
        for (int i = 0; i < loops.Count; i++)
        {
            if (Math.Abs(loops[i].Area) < minArea)
            {
                loops[i].Points.Clear();
                dropped++;
            }
        }
        loops.RemoveAll(l => l.Points.Count == 0);
        RecomputeParents(loops);

        if (keepLargestOnly)
        {
            var largest = loops.Where(l => !l.IsHole).OrderByDescending(l => Math.Abs(l.Area)).FirstOrDefault();
            var kept = new List<Loop2>();
            if (largest != null)
            {
                kept.Add(largest);
                int largestIndex = loops.IndexOf(largest);
                foreach (var loop in loops)
                    if (loop.IsHole && loop.ParentOuter == largestIndex) kept.Add(loop);
            }
            loops = kept;
            RecomputeParents(loops);
        }
        loops.RemoveAll(l => l.IsHole && l.ParentOuter < 0);
        return loops;
    }

    /// <summary>Bounding box of a collection of loops; returns zero bounds when empty.</summary>
    public static (V2 Min, V2 Max) LoopBounds(IEnumerable<Loop2> loops)
    {
        bool any = false;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var loop in loops)
        {
            foreach (var p in loop.Points)
            {
                any = true;
                if (p.X < minX) minX = p.X;
                if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.Y > maxY) maxY = p.Y;
            }
        }
        return any ? (new V2(minX, minY), new V2(maxX, maxY)) : (new V2(0, 0), new V2(0, 0));
    }
}
