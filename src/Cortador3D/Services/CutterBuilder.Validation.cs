using Cortador3D.Models;

namespace Cortador3D.Services;

public static partial class CutterBuilder
{
    // ------------------------------------------------------------------ validation
    public static MeshValidation ValidateMesh(MeshData mesh)
    {
        var v = new MeshValidation();
        var edges = new Dictionary<long, int>();
        int degenerate = 0;
        double volume6 = 0;
        foreach (var t in mesh.Triangles)
        {
            var a = mesh.Vertices[t.A]; var b = mesh.Vertices[t.B]; var c = mesh.Vertices[t.C];
            var cross = V3.Cross(b - a, c - a);
            if (cross.Length * 0.5 < 1e-9) { degenerate++; continue; }
            volume6 += V3.Dot(a, V3.Cross(b, c));
            foreach (var (u, w) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                long key = u < w ? ((long)u << 32) | (uint)w : ((long)w << 32) | (uint)u;
                edges[key] = edges.TryGetValue(key, out int c0) ? c0 + 1 : 1;
            }
        }
        v.OpenEdges = edges.Values.Count(c => c == 1);
        v.NonManifoldEdges = edges.Values.Count(c => c > 2);
        v.DegenerateTriangles = degenerate;
        v.VolumeCm3 = volume6 / 6000.0; // mm^3 -> cm^3
        v.IsValid = v.OpenEdges == 0 && v.NonManifoldEdges == 0 && v.DegenerateTriangles == 0 && v.VolumeCm3 > 0.0005 && mesh.Triangles.Count > 0;
        if (v.OpenEdges > 0) v.Errors.Add($"{v.OpenEdges} aristas abiertas");
        if (v.NonManifoldEdges > 0) v.Errors.Add($"{v.NonManifoldEdges} aristas no manufold");
        if (v.DegenerateTriangles > 0) v.Errors.Add($"{v.DegenerateTriangles} triángulos degenerados");
        if (v.VolumeCm3 <= 0.0005) v.Errors.Add("Volumen nulo o negativo");
        return v;
    }
}
