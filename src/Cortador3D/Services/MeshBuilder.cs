using Clipper2Lib;
using Cortador3D.Models;

namespace Cortador3D.Services;

/// <summary>Low-level watertight mesh generators: closed profile sweeps, tube sweeps and polygon extrusions.</summary>
public static class MeshBuilder
{
    /// <summary>
    /// Sweeps a closed profile in (lateral offset d, height z) along a closed 2D loop.
    /// Both the profile and the loop are closed, so the result is a watertight torus-like solid.
    /// </summary>
    public static bool SweepClosedProfile(MeshData target, IReadOnlyList<V2> loop, IReadOnlyList<(double D, double Z)> profile, RegionKind region, out string error)
    {
        error = "";
        int N = loop.Count, K = profile.Count;
        if (N < 3 || K < 3) { error = "Perfil o contorno demasiado cortos."; return false; }
        if (PolygonOps.SignedArea(loop) < 0)
        {
            var copy = new List<V2>(loop); copy.Reverse(); return SweepClosedProfile(target, copy, profile, region, out error);
        }
        // Miter vectors (pointing to the right of a CCW loop, i.e. towards the outside of the shape).
        var miters = new V2[N];
        for (int i = 0; i < N; i++)
        {
            var p = loop[i];
            var pp = loop[(i - 1 + N) % N];
            var pn = loop[(i + 1) % N];
            var ePrev = (p - pp).Normalized();
            var eNext = (pn - p).Normalized();
            var rPrev = PolygonOps.RightNormal(ePrev);
            var rNext = PolygonOps.RightNormal(eNext);
            miters[i] = PolygonOps.MiterVector(rPrev, rNext, limit: 2.4);
        }
        var local = new MeshData();
        // vertex index = i * K + k
        for (int i = 0; i < N; i++)
        {
            var p = loop[i]; var m = miters[i];
            for (int k = 0; k < K; k++)
            {
                var (d, z) = profile[k];
                local.AddVertex(new V3(p.X + d * m.X, p.Y + d * m.Y, z));
            }
        }
        for (int i = 0; i < N; i++)
        {
            int ni = (i + 1) % N;
            for (int k = 0; k < K; k++)
            {
                int nk = (k + 1) % K;
                int a = i * K + k, b = ni * K + k, c = ni * K + nk, d = i * K + nk;
                AddQuad(local, a, b, c, d, region);
            }
        }
        local.EnsureOutward();
        // Basic topological check for this shell.
        if (!IsEdgeManifold(local)) { error = "El barrido del perfil generó una malla no cerrada."; return false; }
        target.Append(local);
        return true;
    }

    /// <summary>Sweeps a circular cross-section along an open 3D polyline and closes the ends with fan caps.</summary>
    public static MeshData SweepTube(IReadOnlyList<V3> path, double radius, int sides, RegionKind region)
    {
        var local = new MeshData();
        int N = path.Count;
        sides = Math.Max(3, sides);
        if (N < 2) return local;
        var tangents = new V3[N];
        for (int i = 0; i < N; i++)
        {
            var prev = i > 0 ? path[i - 1] : path[i];
            var next = i < N - 1 ? path[i + 1] : path[i];
            var t = (next - prev).Normalized();
            tangents[i] = t;
        }
        // Initial normal: choose a stable vector not parallel to the first tangent.
        var t0 = tangents[0];
        var reference = Math.Abs(V3.Dot(t0, new V3(0, 1, 0))) < 0.9 ? new V3(0, 1, 0) : new V3(1, 0, 0);
        var normal = (reference - t0 * V3.Dot(reference, t0)).Normalized();
        var ring = new int[N, sides];
        for (int i = 0; i < N; i++)
        {
            var t = tangents[i];
            normal = (normal - t * V3.Dot(normal, t)).Normalized();
            var binormal = V3.Cross(t, normal).Normalized();
            var p = path[i];
            for (int s = 0; s < sides; s++)
            {
                double ang = 2 * Math.PI * s / sides;
                var v = p + normal * (Math.Cos(ang) * radius) + binormal * (Math.Sin(ang) * radius);
                ring[i, s] = local.AddVertex(v);
            }
        }
        for (int i = 0; i < N - 1; i++)
        {
            for (int s = 0; s < sides; s++)
            {
                int ns = (s + 1) % sides;
                int a = ring[i, s], b = ring[i + 1, s], c = ring[i + 1, ns], d = ring[i, ns];
                AddQuad(local, a, b, c, d, region);
            }
        }
        // End caps (fan around the path endpoints).
        int c0 = local.AddVertex(path[0]);
        int c1 = local.AddVertex(path[N - 1]);
        for (int s = 0; s < sides; s++)
        {
            int ns = (s + 1) % sides;
            local.AddTriangle(c0, ring[0, ns], ring[0, s], region);
            local.AddTriangle(c1, ring[N - 1, s], ring[N - 1, ns], region);
        }
        local.EnsureOutward();
        return local;
    }

    /// <summary>Extrudes closed polygons with holes between z0 and z1 using ear-cut-free robust tessellation (LibTess).</summary>
    public static void ExtrudePolygons(MeshData target, IReadOnlyList<PolyWithHoles> polys, double z0, double z1, RegionKind region)
    {
        static V2 Snap(V2 p) => new(Math.Round(p.X, 3), Math.Round(p.Y, 3));
        // Removes duplicate and collinear vertices so Clipper's triangulator never emits zero-area triangles
        // (which would leave unmatched edges and break watertightness).
        static List<V2> CleanContour(IEnumerable<V2> raw)
        {
            var pts = PolygonOps.RemoveConsecutiveDuplicates(raw.Select(Snap).ToList(), true, 1e-6);
            bool changed = true; int guard = 0;
            while (changed && guard++ < 200 && pts.Count > 3)
            {
                changed = false;
                for (int i = 0; i < pts.Count; i++)
                {
                    var prev = pts[(i - 1 + pts.Count) % pts.Count];
                    var cur = pts[i];
                    var next = pts[(i + 1) % pts.Count];
                    double cr = V2.Cross(cur - prev, next - cur);
                    if (Math.Abs(cr) < 1e-9 && V2.Dot(cur - prev, next - cur) > 0)
                    {
                        pts.RemoveAt(i);
                        changed = true;
                        break;
                    }
                }
            }
            return pts;
        }

        foreach (var poly in polys)
        {
            if (poly.Outer.Count < 3) continue;
            var local = new MeshData();
            // Normalise orientations: outer CCW, holes CW. Coordinates are snapped to 0.001 mm so that
            // cap vertices from Clipper's triangulator and wall vertices merge exactly during compaction.
            var outer = CleanContour(poly.Outer);
            if (outer.Count < 3) continue;
            if (PolygonOps.SignedArea(outer) < 0) outer.Reverse();
            var holes = new List<List<V2>>();
            foreach (var hRaw in poly.Holes)
            {
                var h = CleanContour(hRaw);
                if (h.Count < 3) continue;
                if (PolygonOps.SignedArea(h) > 0) h.Reverse();
                holes.Add(h);
            }

            // Triangulate the cap with holes using Clipper2's robust triangulator.
            var contours = new PathsD();
            void AddContourPath(List<V2> c)
            {
                var p = new PathD();
                foreach (var v in c) p.Add(new PointD(v.X, v.Y));
                contours.Add(p);
            }
            AddContourPath(outer);
            foreach (var h in holes) AddContourPath(h);
            var capTris = new List<(V2 A, V2 B, V2 C)>();
            try
            {
                var triResult = Clipper.Triangulate(contours, 3, out PathsD triPaths, false);
                if (triResult == TriangulateResult.success)
                {
                    foreach (var tp in triPaths)
                    {
                        var pts = tp.Select(pt => new V2(Math.Round(pt.x, 3), Math.Round(pt.y, 3))).ToList();
                        if (pts.Count > 1 && (pts[0] - pts[^1]).LengthSq < 1e-12) pts.RemoveAt(pts.Count - 1);
                        if (pts.Count < 3) continue;
                        for (int i = 1; i + 1 < pts.Count; i++)
                        {
                            var a = pts[0]; var b = pts[i]; var c = pts[i + 1];
                            double area2 = V2.Cross(b - a, c - a);
                            if (Math.Abs(area2) < 1e-8) continue;
                            if (area2 < 0) (b, c) = (c, b);
                            capTris.Add((a, b, c));
                        }
                    }
                }
            }
            catch
            {
                capTris.Clear();
            }
            if (capTris.Count == 0) continue;

            // Top and bottom caps.
            foreach (var (a, b, c) in capTris)
            {
                int ta = local.AddVertex(new V3(a.X, a.Y, z1));
                int tb = local.AddVertex(new V3(b.X, b.Y, z1));
                int tc = local.AddVertex(new V3(c.X, c.Y, z1));
                local.AddTriangle(ta, tb, tc, region);
                int ba = local.AddVertex(new V3(a.X, a.Y, z0));
                int bb = local.AddVertex(new V3(b.X, b.Y, z0));
                int bc = local.AddVertex(new V3(c.X, c.Y, z0));
                local.AddTriangle(ba, bc, bb, region);
            }
            // Side walls: outer then holes. Both lists are oriented with material on the left.
            void AddWalls(List<V2> contour)
            {
                int n = contour.Count;
                var top = new int[n]; var bot = new int[n];
                for (int i = 0; i < n; i++)
                {
                    top[i] = local.AddVertex(new V3(contour[i].X, contour[i].Y, z1));
                    bot[i] = local.AddVertex(new V3(contour[i].X, contour[i].Y, z0));
                }
                for (int i = 0; i < n; i++)
                {
                    int ni = (i + 1) % n;
                    AddQuad(local, bot[i], bot[ni], top[ni], top[i], region);
                }
            }
            AddWalls(outer);
            foreach (var h in holes) AddWalls(h);
            local.EnsureOutward();
            target.Append(local);
        }
    }

    private static void AddQuad(MeshData mesh, int a, int b, int c, int d, RegionKind region)
    {
        mesh.AddTriangle(a, b, c, region);
        mesh.AddTriangle(a, c, d, region);
    }

    public static bool IsEdgeManifold(MeshData mesh)
    {
        var edges = new Dictionary<long, int>();
        foreach (var t in mesh.Triangles)
        {
            if (t.A == t.B || t.B == t.C || t.A == t.C) return false;
            foreach (var (u, v) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                long key = u < v ? ((long)u << 32) | (uint)v : ((long)v << 32) | (uint)u;
                if (!edges.TryGetValue(key, out int count)) edges[key] = 1; else edges[key] = count + 1;
            }
        }
        return edges.Values.All(c => c == 2);
    }
}

