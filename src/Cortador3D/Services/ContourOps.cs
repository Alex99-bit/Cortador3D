using Cortador3D.Models;

namespace Cortador3D.Services;

/// <summary>
/// High-fidelity contour post-processing: corner-preserving smoothing and curvature-adaptive
/// simplification, with an optional per-contour vertex budget.
/// </summary>
public static class ContourOps
{
    private const double CornerAngleDeg = 60.0;
    private const int CornerWindow = 4;
    private const double MinBudgetTolerance = 0.002;
    private const double MaxBudgetTolerance = 10.0;

    /// <summary>
    /// Smooths a closed dense contour and simplifies it to stay within <paramref name="tolerance"/> (mm).
    /// When <paramref name="maxVertices"/> is provided, the tolerance is adapted so that the result uses
    /// as many vertices as needed up to that budget (smaller budget = coarser, larger = more faithful).
    /// </summary>
    public static List<V2> SmoothSimplifyClosed(IReadOnlyList<V2> raw, int smoothingIterations,
        bool preserveCorners, double tolerance, int? maxVertices = null)
    {
        var clean = PolygonOps.RemoveConsecutiveDuplicates(raw, true);
        if (clean.Count < 4) return clean;

        smoothingIterations = Math.Clamp(smoothingIterations, 0, 4);
        tolerance = Math.Max(0, tolerance);

        var corners = preserveCorners ? FindCorners(clean) : new List<int>();

        if (corners.Count >= 2)
        {
            var segments = new List<List<V2>>(corners.Count);
            for (int c = 0; c < corners.Count; c++)
            {
                int a = corners[c];
                int b = corners[(c + 1) % corners.Count];
                var seg = ExtractOpenSegment(clean, a, b);
                if (smoothingIterations > 0) seg = PolygonOps.ChaikinOpen(seg, smoothingIterations);
                segments.Add(seg);
            }

            if (maxVertices is int budget && budget > 0)
            {
                var budgeted = ApplyBudgetSegments(segments, budget);
                if (budgeted != null) return budgeted;
                // Too many protected corners for the requested budget: fall back to a closed simplification.
            }
            else
            {
                var simplified = ConcatSegments(segments, tolerance);
                if (simplified.Count >= 3) return simplified;
            }
        }

        var smoothed = clean;
        if (smoothingIterations > 0) smoothed = PolygonOps.ChaikinClosed(smoothed, smoothingIterations);

        if (maxVertices is int closedBudget && closedBudget > 0)
        {
            var budgeted = ApplyBudgetClosed(smoothed, closedBudget);
            if (budgeted.Count >= 3) return budgeted;
        }

        var res = PolygonOps.SimplifyClosed(smoothed, tolerance);
        return res.Count >= 3 ? res : smoothed;
    }

    private static List<V2>? ApplyBudgetSegments(List<List<V2>> segments, int budget)
    {
        var best = ConcatSegments(segments, MinBudgetTolerance);
        if (best.Count <= budget) return best;
        var worst = ConcatSegments(segments, MaxBudgetTolerance);
        if (worst.Count > budget) return null;

        double lo = MinBudgetTolerance, hi = MaxBudgetTolerance;
        for (int it = 0; it < 18; it++)
        {
            double mid = Math.Sqrt(lo * hi);
            var candidate = ConcatSegments(segments, mid);
            if (candidate.Count <= budget)
            {
                hi = mid;
                best = candidate;
            }
            else
            {
                lo = mid;
            }
        }
        return best;
    }

    private static List<V2> ApplyBudgetClosed(List<V2> smoothed, int budget)
    {
        var best = PolygonOps.SimplifyClosed(smoothed, MinBudgetTolerance);
        if (best.Count <= budget) return best.Count >= 3 ? best : smoothed;

        double lo = MinBudgetTolerance, hi = MaxBudgetTolerance;
        var atMax = PolygonOps.SimplifyClosed(smoothed, hi);
        if (atMax.Count > budget)
        {
            // Extremely low budget: keep the coarse fallback rather than looping forever.
            return atMax.Count >= 3 ? atMax : smoothed;
        }
        best = atMax;
        for (int it = 0; it < 18; it++)
        {
            double mid = Math.Sqrt(lo * hi);
            var candidate = PolygonOps.SimplifyClosed(smoothed, mid);
            if (candidate.Count <= budget)
            {
                hi = mid;
                best = candidate;
            }
            else
            {
                lo = mid;
            }
        }
        return best.Count >= 3 ? best : smoothed;
    }

    private static List<V2> ConcatSegments(List<List<V2>> segments, double tolerance)
    {
        var result = new List<V2>();
        foreach (var seg in segments)
        {
            var simplified = tolerance > 0 ? PolygonOps.SimplifyOpen(seg, tolerance) : seg;
            int start = 0;
            if (result.Count > 0 && simplified.Count > 0 &&
                (result[^1] - simplified[0]).LengthSq < 1e-14)
                start = 1;
            for (int i = start; i < simplified.Count; i++) result.Add(simplified[i]);
        }
        // The last point of the final segment is the first corner again (closing duplicate).
        if (result.Count > 1 && (result[0] - result[^1]).LengthSq < 1e-12) result.RemoveAt(result.Count - 1);
        return PolygonOps.RemoveConsecutiveDuplicates(result, true);
    }

    private static List<V2> ExtractOpenSegment(List<V2> pts, int a, int b)
    {
        var seg = new List<V2>();
        int n = pts.Count;
        int i = a;
        int guard = 0;
        while (guard++ <= n)
        {
            seg.Add(pts[i]);
            if (i == b) break;
            i = (i + 1) % n;
        }
        return seg;
    }

    /// <summary>Finds sharp corners on a dense contour using a local turning-angle maximum.</summary>
    private static List<int> FindCorners(List<V2> pts)
    {
        int n = pts.Count;
        var corners = new List<int>();
        if (n < 10) return corners;
        int k = Math.Min(CornerWindow, Math.Max(1, n / 8));
        var turn = new double[n];
        for (int i = 0; i < n; i++)
        {
            var a = pts[(i - k + n) % n];
            var b = pts[i];
            var c = pts[(i + k) % n];
            var v1 = b - a;
            var v2 = c - b;
            double l1 = v1.Length, l2 = v2.Length;
            if (l1 < 1e-9 || l2 < 1e-9) continue;
            double cos = Math.Clamp(V2.Dot(v1, v2) / (l1 * l2), -1.0, 1.0);
            turn[i] = Math.Acos(cos) * 180.0 / Math.PI;
        }
        var isPeak = new bool[n];
        for (int i = 0; i < n; i++)
        {
            if (turn[i] < CornerAngleDeg) continue;
            bool peak = true;
            for (int j = -k; j <= k; j++)
            {
                if (j == 0) continue;
                int idx = (i + j + n) % n;
                if (turn[idx] > turn[i] + 1e-9 ||
                    (Math.Abs(turn[idx] - turn[i]) <= 1e-9 && idx < i))
                {
                    peak = false;
                    break;
                }
            }
            if (peak) isPeak[i] = true;
        }
        for (int i = 0; i < n; i++) if (isPeak[i]) corners.Add(i);

        // Merge peaks that sit within one window of each other around the wrap-around.
        if (corners.Count > 2 && corners[0] + n - corners[^1] <= k * 2)
        {
            int first = corners[0], last = corners[^1];
            if (turn[first] >= turn[last]) corners.RemoveAt(corners.Count - 1);
            else corners.RemoveAt(0);
        }
        return corners;
    }
}
