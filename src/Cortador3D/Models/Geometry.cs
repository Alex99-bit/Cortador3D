using System.Text.Json.Serialization;
using Cortador3D.Services;

namespace Cortador3D.Models;

public readonly record struct V2(double X, double Y)
{
    public static V2 operator +(V2 a, V2 b) => new(a.X + b.X, a.Y + b.Y);
    public static V2 operator -(V2 a, V2 b) => new(a.X - b.X, a.Y - b.Y);
    public static V2 operator *(V2 a, double s) => new(a.X * s, a.Y * s);
    public static V2 operator /(V2 a, double s) => new(a.X / s, a.Y / s);
    public double Length => Math.Sqrt(X * X + Y * Y);
    public double LengthSq => X * X + Y * Y;
    public V2 Normalized() { var l = Length; return l < 1e-12 ? new V2(1, 0) : new V2(X / l, Y / l); }
    public static double Dot(V2 a, V2 b) => a.X * b.X + a.Y * b.Y;
    public static double Cross(V2 a, V2 b) => a.X * b.Y - a.Y * b.X;
    public static V2 Lerp(V2 a, V2 b, double t) => new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
}

public readonly record struct V3(double X, double Y, double Z)
{
    public static V3 operator +(V3 a, V3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    public static V3 operator -(V3 a, V3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    public static V3 operator *(V3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);
    public static V3 Cross(V3 a, V3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    public static double Dot(V3 a, V3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    public double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
    public double LengthSq => X * X + Y * Y + Z * Z;
    public V3 Normalized() { var l = Length; return l < 1e-12 ? new V3(0, 0, 1) : new V3(X / l, Y / l, Z / l); }
}

public sealed class Loop2
{
    public List<V2> Points { get; set; } = new();
    public bool IsHole { get; set; }
    public int ParentOuter { get; set; } = -1;
    public double Area { get; set; }
    public V2 Centroid { get; set; }
    public V2 Min { get; set; }
    public V2 Max { get; set; }

    [JsonIgnore] public double Width => Max.X - Min.X;
    [JsonIgnore] public double Height => Max.Y - Min.Y;

    public void Recalculate()
    {
        double a = 0, cx = 0, cy = 0;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        int n = Points.Count;
        for (int i = 0; i < n; i++)
        {
            var p = Points[i];
            var q = Points[(i + 1) % n];
            double cr = p.X * q.Y - q.X * p.Y;
            a += cr;
            cx += (p.X + q.X) * cr;
            cy += (p.Y + q.Y) * cr;
            if (p.X < minX) minX = p.X;
            if (p.Y < minY) minY = p.Y;
            if (p.X > maxX) maxX = p.X;
            if (p.Y > maxY) maxY = p.Y;
        }
        Area = a * 0.5;
        Centroid = Math.Abs(a) > 1e-12 ? new V2(cx / (3 * a), cy / (3 * a)) : (n > 0 ? Points[0] : new V2(0, 0));
        Min = new V2(minX, minY);
        Max = new V2(maxX, maxY);
    }

    public void EnsureCcw()
    {
        Recalculate();
        if (Area < 0)
        {
            Points.Reverse();
            Area = -Area;
        }
    }

    public bool ContainsPoint(V2 p)
    {
        bool inside = false;
        int n = Points.Count;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var pi = Points[i];
            var pj = Points[j];
            if (((pi.Y > p.Y) != (pj.Y > p.Y)) &&
                (p.X < (pj.X - pi.X) * (p.Y - pi.Y) / (pj.Y - pi.Y) + pi.X))
            {
                inside = !inside;
            }
        }
        return inside;
    }

    public Loop2 Clone() => new()
    {
        Points = new List<V2>(Points), IsHole = IsHole, ParentOuter = ParentOuter,
        Area = Area, Centroid = Centroid, Min = Min, Max = Max
    };
}

/// <summary>Outer loop (CCW) with zero or more hole loops (CW) describing a filled 2D region.</summary>
public sealed class PolyWithHoles
{
    public List<V2> Outer { get; set; } = new();
    public List<List<V2>> Holes { get; set; } = new();

    public double Area()
    {
        double a = Math.Abs(PolygonOps.SignedArea(Outer));
        foreach (var h in Holes) a -= Math.Abs(PolygonOps.SignedArea(h));
        return a;
    }
}

/// <summary>2D shape extracted from an image or 3D model, already scaled to millimetres and centred.</summary>
public sealed class ShapeData
{
    public List<Loop2> Loops { get; set; } = new();
    public List<List<V2>> DetailLines { get; set; } = new();
    public double WidthMm { get; set; }
    public double HeightMm { get; set; }
    public string SourceDescription { get; set; } = "";
    public List<string> Diagnostics { get; set; } = new();

    [JsonIgnore] public Loop2? Primary => Loops.Where(l => !l.IsHole).OrderByDescending(l => l.Area).FirstOrDefault();
}

public enum RegionKind
{
    Body = 0,
    Flange = 1,
    Plate = 2,
    Detail = 3,
    Handle = 4
}

public sealed class Triangle3
{
    public int A { get; set; }
    public int B { get; set; }
    public int C { get; set; }
    public RegionKind Region { get; set; }
}

public sealed class MeshData
{
    public List<V3> Vertices { get; set; } = new();
    public List<Triangle3> Triangles { get; set; } = new();

    public int AddVertex(V3 v) { Vertices.Add(v); return Vertices.Count - 1; }
    public void AddTriangle(int a, int b, int c, RegionKind region) => Triangles.Add(new Triangle3 { A = a, B = b, C = c, Region = region });

    public void Append(MeshData other, RegionKind? overrideRegion = null)
    {
        int offset = Vertices.Count;
        Vertices.AddRange(other.Vertices);
        foreach (var t in other.Triangles)
            Triangles.Add(new Triangle3 { A = t.A + offset, B = t.B + offset, C = t.C + offset, Region = overrideRegion ?? t.Region });
    }

    public (V3 Min, V3 Max) Bounds()
    {
        if (Vertices.Count == 0) return (new V3(0, 0, 0), new V3(0, 0, 0));
        double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
        foreach (var v in Vertices)
        {
            if (v.X < minX) minX = v.X; if (v.X > maxX) maxX = v.X;
            if (v.Y < minY) minY = v.Y; if (v.Y > maxY) maxY = v.Y;
            if (v.Z < minZ) minZ = v.Z; if (v.Z > maxZ) maxZ = v.Z;
        }
        return (new V3(minX, minY, minZ), new V3(maxX, maxY, maxZ));
    }

    public double SignedVolume()
    {
        double vol = 0;
        foreach (var t in Triangles)
        {
            var a = Vertices[t.A]; var b = Vertices[t.B]; var c = Vertices[t.C];
            vol += V3.Dot(a, V3.Cross(b, c)) / 6.0;
        }
        return vol;
    }

    public void Flip()
    {
        foreach (var t in Triangles) (t.B, t.C) = (t.C, t.B);
    }

    public void EnsureOutward()
    {
        if (SignedVolume() < 0) Flip();
    }

    /// <summary>Re-indexes vertices so only used ones remain, merging exact duplicates.</summary>
    public MeshData Compact()
    {
        var result = new MeshData();
        var map = new Dictionary<(long, long, long), int>();
        int MapVertex(int i)
        {
            var v = Vertices[i];
            var key = ((long)Math.Round(v.X * 1e5), (long)Math.Round(v.Y * 1e5), (long)Math.Round(v.Z * 1e5));
            if (map.TryGetValue(key, out int existing)) return existing;
            int idx = result.AddVertex(v);
            map[key] = idx;
            return idx;
        }
        foreach (var t in Triangles)
        {
            int a = MapVertex(t.A), b = MapVertex(t.B), c = MapVertex(t.C);
            if (a == b || b == c || a == c) continue;
            result.AddTriangle(a, b, c, t.Region);
        }
        return result;
    }
}

public sealed class MeshValidation
{
    public bool IsValid { get; set; }
    public int OpenEdges { get; set; }
    public int NonManifoldEdges { get; set; }
    public int DegenerateTriangles { get; set; }
    public double VolumeCm3 { get; set; }
    public List<string> Errors { get; set; } = new();
}

public sealed class BuildStats
{
    public double WidthMm { get; set; }
    public double DepthMm { get; set; }
    public double HeightMm { get; set; }
    public int TriangleCount { get; set; }
    public double VolumeCm3 { get; set; }
    public double ApproxWeightGrams { get; set; }
    public int ContourCount { get; set; }
    public int HoleCount { get; set; }
    public int DetailLineCount { get; set; }
    public bool Watertight { get; set; }
    public double BodyHeightMm { get; set; }
}

public sealed class BuildResult
{
    public MeshData Mesh { get; set; } = new();
    public ShapeData Shape { get; set; } = new();
    public List<string> Diagnostics { get; set; } = new();
    public BuildStats Stats { get; set; } = new();
    public MeshValidation Validation { get; set; } = new();
}
