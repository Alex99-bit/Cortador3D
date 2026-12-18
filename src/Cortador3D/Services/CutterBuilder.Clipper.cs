using Clipper2Lib;
using Cortador3D.Models;

namespace Cortador3D.Services;

public static partial class CutterBuilder
{
    // ------------------------------------------------------------------ clipper helpers
    public static PathsD BuildClipperRegion(IReadOnlyList<Loop2> loops)
    {
        var paths = new PathsD();
        // Outers first (CCW).
        for (int i = 0; i < loops.Count; i++)
        {
            if (loops[i].IsHole || loops[i].Points.Count < 3) continue;
            var p = new PathD();
            foreach (var v in loops[i].Points) p.Add(new PointD(v.X, v.Y));
            if (PolygonOps.SignedArea(loops[i].Points) < 0) p.Reverse();
            paths.Add(p);
        }
        // Holes as CW paths so NonZero/offsetting treat them as cut-outs.
        for (int i = 0; i < loops.Count; i++)
        {
            if (!loops[i].IsHole || loops[i].Points.Count < 3) continue;
            var p = new PathD();
            foreach (var v in loops[i].Points) p.Add(new PointD(v.X, v.Y));
            if (PolygonOps.SignedArea(loops[i].Points) > 0) p.Reverse();
            paths.Add(p);
        }
        return paths;
    }

    public static List<PolyWithHoles> ClipperToPolygons(PathsD paths)
    {
        var outers = new List<(PathD Path, double Area)>();
        var holes = new List<PathD>();
        foreach (var p in paths)
        {
            if (p.Count < 3) continue;
            double a = Math.Abs(Clipper.Area(p));
            if (a < 1e-4) continue;
            if (Clipper.IsPositive(p)) outers.Add((p, a));
            else holes.Add(p);
        }
        var polys = outers.OrderByDescending(o => o.Area).Select(o => new PolyWithHoles
        {
            Outer = o.Path.Select(pt => new V2(pt.x, pt.y)).ToList()
        }).ToList();
        var outerAreas = outers.OrderByDescending(o => o.Area).Select(o => o.Area).ToList();
        foreach (var h in holes)
        {
            var test = new V2(h[0].x, h[0].y);
            int best = -1;
            double bestArea = double.MaxValue;
            for (int i = 0; i < polys.Count; i++)
            {
                if (outerAreas[i] >= bestArea) continue;
                if (PolygonOps.PointInPolygon(test, polys[i].Outer)) { best = i; bestArea = outerAreas[i]; }
            }
            if (best >= 0) polys[best].Holes.Add(h.Select(pt => new V2(pt.x, pt.y)).ToList());
            else polys.Add(new PolyWithHoles { Outer = h.Select(pt => new V2(pt.x, pt.y)).ToList() });
        }
        return polys;
    }
}
