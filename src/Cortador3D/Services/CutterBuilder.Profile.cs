using Clipper2Lib;
using Cortador3D.Models;

namespace Cortador3D.Services;

public static partial class CutterBuilder
{
    // ------------------------------------------------------------------ profile construction
    /// <summary>Cross-section in (lateral offset d, height z): a closed simple polygon swept around each contour.</summary>
    public static List<(double D, double Z)> BuildProfile(CutterConfig cfg, List<string> diags)
    {
        double H = Math.Clamp(cfg.CutHeightMm, 4, 80);
        double t = Math.Clamp(cfg.WallThicknessMm, 0.6, 8);
        double cwReq = Math.Max(0, cfg.EdgeBevelWidthMm);
        double chReq = Math.Max(0, cfg.EdgeBevelHeightMm);

        // Resolve bottom cutting-edge insets (exterior side is +d, interior side is -d).
        double dL0 = -t * 0.5, dR0 = t * 0.5;
        switch (cfg.EdgeStyle)
        {
            case EdgeStyle.Straight:
                break;
            case EdgeStyle.OuterBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, t - 0.3));
                dR0 = t * 0.5 - cw;
                if (cwReq - cw > 0.02) diags.Add($"Bisel exterior limitado a {cw:0.##} mm para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
            case EdgeStyle.InnerBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, t - 0.3));
                dL0 = -t * 0.5 + cw;
                if (cwReq - cw > 0.02) diags.Add($"Bisel interior limitado a {cw:0.##} mm para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
            case EdgeStyle.DoubleBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, (t - 0.3) * 0.5));
                dL0 = -t * 0.5 + cw;
                dR0 = t * 0.5 - cw;
                if (cwReq - cw > 0.02) diags.Add($"Doble bisel limitado a {cw:0.##} mm por lado para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
        }
        double ch = chReq > 0.01 ? Math.Min(chReq, H * 0.4) : 0;
        if (ch <= 0.01) { dL0 = -t * 0.5; dR0 = t * 0.5; }

        if (!cfg.FlangeEnabled)
        {
            var p = new List<(double, double)>();
            if (ch > 0.01)
            {
                p.Add((dL0, 0)); p.Add((dR0, 0)); p.Add((t * 0.5, ch));
                p.Add((t * 0.5, H)); p.Add((-t * 0.5, H)); p.Add((-t * 0.5, ch));
            }
            else
            {
                p.Add((dL0, 0)); p.Add((dR0, 0)); p.Add((t * 0.5, H)); p.Add((-t * 0.5, H));
            }
            return DedupeProfile(p);
        }

        double fw = Math.Clamp(cfg.FlangeWidthMm, 0.0, 20);
        double ft = Math.Clamp(cfg.FlangeThicknessMm, 0.4, 20);
        double fR = t * 0.5 + fw;
        var prof = new List<(double, double)>();

        // The flange always grows OUTWARDS (away from the cookie interior) so the inner cavity stays clean:
        // this preserves small convex features and keeps the stamp plate fitting the inner wall.
        if (cfg.FlangePosition == FlangePosition.Top)
        {
            double minGap = 0.5;
            double maxFt = H - (ch > 0.01 ? ch : 0) - minGap;
            if (maxFt < 0.5)
                throw new CutterBuildException("La altura del cortador es demasiado baja para el bisel y el reborde. Aumenta la altura o reduce el bisel.");
            if (ft > maxFt)
            {
                ft = maxFt;
                diags.Add($"Grosor del reborde superior ajustado a {ft:0.##} mm para dejar sitio al bisel.");
            }
            double zStep = H - ft;
            prof.Add((dL0, 0)); prof.Add((dR0, 0));
            if (ch > 0.01) prof.Add((t * 0.5, ch));
            prof.Add((t * 0.5, zStep));
            prof.Add((fR, zStep)); prof.Add((fR, H));
            prof.Add((-t * 0.5, H));
            if (ch > 0.01) prof.Add((-t * 0.5, ch));
        }
        else
        {
            ft = Math.Min(ft, H * 0.6);
            if (H - ft < 1.5) { ft = Math.Max(0.4, H - 1.5); }
            double cf = ch > 0.01 ? Math.Min(ch, ft * 0.6) : 0;
            bool exteriorChamfer = cfg.EdgeStyle is EdgeStyle.OuterBevel or EdgeStyle.DoubleBevel;
            double inset = 0;
            if (exteriorChamfer && cf > 0.01)
                inset = Math.Min(Math.Max(0, t * 0.5 - dR0), fw * 0.75);
            prof.Add((-t * 0.5, 0));
            if (inset > 0.01)
            {
                prof.Add((fR - inset, 0)); prof.Add((fR, cf)); prof.Add((fR, ft));
            }
            else
            {
                prof.Add((fR, 0)); prof.Add((fR, ft));
            }
            prof.Add((t * 0.5, ft)); prof.Add((t * 0.5, H)); prof.Add((-t * 0.5, H));
            // Closing edge runs straight down the inner wall to (-t/2, 0): the cutting cavity is unaffected.
        }
        return DedupeProfile(prof);
    }

    private static List<(double D, double Z)> DedupeProfile(List<(double D, double Z)> p)
    {
        var res = new List<(double D, double Z)>();
        foreach (var pt in p)
            if (res.Count == 0 || Math.Abs(pt.D - res[^1].D) > 1e-7 || Math.Abs(pt.Z - res[^1].Z) > 1e-7) res.Add(pt);
        if (res.Count > 1 && Math.Abs(res[0].D - res[^1].D) < 1e-7 && Math.Abs(res[0].Z - res[^1].Z) < 1e-7) res.RemoveAt(res.Count - 1);
        return res;
    }

    /// <summary>
    /// Returns a loop whose wall/flange rails are guaranteed to be simple. Very short edges next to sharp
    /// corners (common after simplifying star points) can make an offset invert itself; progressively
    /// collapsing the shortest edges fixes that with minimal shape change before giving up.
    /// </summary>
    private static List<V2> PrepareBodyLoop(List<V2> basePts, double dMin, double dMax, out bool adjusted, out string failure)
    {
        adjusted = false;
        failure = "";
        if (ValidateRails(basePts, dMin, dMax, out failure)) return basePts;
        double maxOff = Math.Max(Math.Abs(dMin), Math.Abs(dMax));
        foreach (double factor in new[] { 0.45, 0.65, 0.9, 1.2, 1.5 })
        {
            double minLen = Math.Max(0.5, maxOff * factor);
            var candidate = CollapseShortEdges(new List<V2>(basePts), minLen);
            if (candidate.Count < 6) continue;
            if (PolygonOps.SignedArea(candidate) < 0) candidate.Reverse();
            if (!PolygonOps.IsSimplePolygon(candidate, out _)) continue;
            if (ValidateRails(candidate, dMin, dMax, out _))
            {
                adjusted = true;
                failure = "";
                return candidate;
            }
        }
        // Fallback: progressively fillet/close tight concave corners. Sharp inward corners (armpits,
        // star valleys, letter joints) can make the offset rails self-intersect even after collapsing
        // short edges; a small rounded fillet is physically required for a printable manifold wall.
        // Closing with round joins rounds concave notches just enough for the flange/wall offset to
        // stay simple. Clipper returns dense arc points, so collapse micro-edges before validation.
        foreach (double factor in new[] { 0.3, 0.45, 0.6, 0.8, 1.0, 1.25, 1.5, 1.85 })
        {
            var closed = CloseConcaveCorners(basePts, maxOff * factor);
            if (closed is null || closed.Count < 6) continue;
            if (PolygonOps.SignedArea(closed) < 0) closed.Reverse();
            foreach (double simplifyFactor in new[] { 0.35, 0.55, 0.8 })
            {
                var candidate = simplifyFactor > 0
                    ? CollapseShortEdges(new List<V2>(closed), maxOff * simplifyFactor)
                    : closed;
                if (candidate.Count < 6) continue;
                if (PolygonOps.SignedArea(candidate) < 0) candidate.Reverse();
                if (!PolygonOps.IsSimplePolygon(candidate, out _)) continue;
                if (ValidateRails(candidate, dMin, dMax, out _))
                {
                    adjusted = true;
                    failure = "";
                    return candidate;
                }
            }
        }
        // Last resort: slightly inset the contour until both rails fit. This only triggers on shapes
        // where the requested wall/flange width is marginally too large for a tight notch.
        foreach (double inset in new[] { 0.1, 0.2, 0.3, 0.45, 0.6, 0.8, 1.0, 1.25, 1.5, 2.0 })
        {
            var shrunk = InsetLoop(basePts, inset);
            if (shrunk is null || shrunk.Count < 6) continue;
            if (PolygonOps.SignedArea(shrunk) < 0) shrunk.Reverse();
            if (!PolygonOps.IsSimplePolygon(shrunk, out _)) continue;
            if (ValidateRails(shrunk, dMin, dMax, out _))
            {
                adjusted = true;
                failure = "";
                return shrunk;
            }
        }
        ValidateRails(basePts, dMin, dMax, out failure);
        return basePts;
    }

    private static List<V2>? OffsetLoop(List<V2> pts, double delta)
    {
        try
        {
            var path = new PathD();
            foreach (var p in pts) path.Add(new PointD(p.X, p.Y));
            var paths = new PathsD { path };
            var offset = Clipper.InflatePaths(paths, delta, JoinType.Round, EndType.Polygon, 2.0, 3, 0.05);
            PathD? best = null;
            double bestArea = 0;
            foreach (var p in offset)
            {
                double a = Math.Abs(Clipper.Area(p));
                if (a > bestArea) { bestArea = a; best = p; }
            }
            if (best is null || best.Count < 3) return null;
            var result = new List<V2>(best.Count);
            foreach (var p in best) result.Add(new V2(p.x, p.y));
            result = PolygonOps.RemoveConsecutiveDuplicates(result, true);
            if (result.Count >= 3 && PolygonOps.SignedArea(result) < 0) result.Reverse();
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static List<V2>? CloseConcaveCorners(List<V2> pts, double radius)
    {
        if (radius <= 0.05) return null;
        // Closing = dilate (+r) then erode (-r). Rounds concave corners, preserving convex silhouette.
        var dilated = OffsetLoop(pts, radius);
        if (dilated is null) return null;
        return OffsetLoop(dilated, -radius);
    }

    private static List<V2>? InsetLoop(List<V2> pts, double distance) => distance > 0.01 ? OffsetLoop(pts, -distance) : null;

    private static List<V2> CollapseShortEdges(List<V2> pts, double minLen)
    {
        int guard = 0;
        while (guard++ < 300 && pts.Count > 6)
        {
            int n = pts.Count;
            int best = -1; double shortest = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double len = (pts[(i + 1) % n] - pts[i]).Length;
                if (len < minLen && len < shortest) { shortest = len; best = i; }
            }
            if (best < 0) break;
            int a = best, b = (best + 1) % n, prev = (best - 1 + n) % n, next = (best + 2) % n;
            double costA = Math.Abs(V2.Cross(pts[a] - pts[prev], pts[b] - pts[a]));
            double costB = Math.Abs(V2.Cross(pts[b] - pts[a], pts[next] - pts[b]));
            pts.RemoveAt(costA <= costB ? a : b);
        }
        return pts;
    }

    private static bool ValidateRails(List<V2> loop, double dMin, double dMax, out string error)
    {
        error = "";
        int N = loop.Count;
        var miters = new V2[N];
        for (int i = 0; i < N; i++)
        {
            var p = loop[i]; var pp = loop[(i - 1 + N) % N]; var pn = loop[(i + 1) % N];
            var rPrev = PolygonOps.RightNormal((p - pp).Normalized());
            var rNext = PolygonOps.RightNormal((pn - p).Normalized());
            miters[i] = PolygonOps.MiterVector(rPrev, rNext, limit: 2.4);
        }
        double centerArea = PolygonOps.SignedArea(loop);
        foreach (double d in new[] { dMin, dMax })
        {
            var rail = new List<V2>(N);
            for (int i = 0; i < N; i++) rail.Add(loop[i] + miters[i] * d);
            bool simple = PolygonOps.IsSimplePolygon(rail, out _);
            if (!simple || PolygonOps.SignedArea(rail) * Math.Sign(centerArea) <= 1e-3)
            {
                error = d >= 0
                    ? "El reborde o bisel exterior es demasiado ancho para las zonas cóncavas de la figura: se solapa consigo mismo. Reduce el ancho del reborde, aumenta el suavizado o usa una figura más simple."
                    : "El grosor de pared o el bisel interior es demasiado grande para los huecos estrechos de la figura. Reduce el grosor de pared, el bisel o aumenta el tamaño.";
                return false;
            }
        }
        return true;
    }
}
