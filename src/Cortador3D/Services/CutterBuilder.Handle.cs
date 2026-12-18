using Cortador3D.Models;

namespace Cortador3D.Services;

public static partial class CutterBuilder
{
    // ------------------------------------------------------------------ handle
    private static MeshData BuildBridgeHandle(ShapeData shape, List<Loop2> loops, CutterConfig cfg, double H, double t, List<string> diags, out bool built)
    {
        built = false;
        var primary = loops.Where(l => !l.IsHole).OrderByDescending(l => l.Area).First();
        double angle = cfg.HandleAngleDeg * Math.PI / 180.0;
        var dir = new V2(Math.Cos(angle), Math.Sin(angle));
        // Use the centre of the full figure bounds so the handle is visually centred.
        var boundsMin = new V2(loops.Min(l => l.Min.X), loops.Min(l => l.Min.Y));
        var boundsMax = new V2(loops.Max(l => l.Max.X), loops.Max(l => l.Max.Y));
        var center = new V2((boundsMin.X + boundsMax.X) * 0.5, (boundsMin.Y + boundsMax.Y) * 0.5);
        var ts = new List<double>();
        int n = primary.Points.Count;
        for (int i = 0; i < n; i++)
        {
            var p = primary.Points[i]; var q = primary.Points[(i + 1) % n];
            var e = q - p;
            double denom = V2.Cross(dir, e);
            if (Math.Abs(denom) < 1e-12) continue;
            double tt = V2.Cross(p - center, e) / denom;
            double u = V2.Cross(p - center, dir) / denom;
            if (u >= 0 && u < 1) ts.Add(tt);
        }
        if (ts.Count < 2)
        {
            diags.Add("No se pudo colocar el asa: la línea central no corta la pared en dos puntos. Prueba otro ángulo de asa.");
            return new MeshData();
        }
        ts.Sort();
        double tMin = ts[0], tMax = ts[^1];
        double radius = Math.Clamp(cfg.HandleDiameterMm * 0.5, 1.5, 12);
        double span = tMax - tMin;
        if (span < Math.Max(18, radius * 4 + 6))
        {
            diags.Add("No se pudo colocar el asa: la figura es demasiado estrecha en esa dirección. Prueba otro ángulo o aumenta el tamaño.");
            return new MeshData();
        }
        double lift = Math.Clamp(cfg.HandleFootLiftMm, 0.3, 4.0);
        double zEmbed = H - Math.Min(lift, H * 0.5);
        double requestedTop = H + Math.Clamp(cfg.HandleHeightMm, 3, 60);
        double topZ = Math.Max(requestedTop, H + radius + 2.0);
        if (Math.Abs(topZ - requestedTop) > 0.05)
            diags.Add($"Altura del asa ajustada a {topZ - H:0.#} mm para dejar espacio libre suficiente.");
        double zc = topZ - radius;
        double rc = Math.Min(Math.Max(radius * 1.5, 2.0), (zc - zEmbed) * 0.45);
        rc = Math.Min(rc, span * 0.22);
        rc = Math.Max(rc, 0.5);

        var path2d = new List<(double T, double Z)>();
        path2d.Add((tMin, zEmbed));
        // Left leg rising to the start of the left arc.
        const int arcSegs = 10;
        for (int i = 0; i <= arcSegs; i++)
        {
            double a = Math.PI - (Math.PI * 0.5) * i / arcSegs; // 180° -> 90°
            path2d.Add((tMin + rc + rc * Math.Cos(a), zc - rc + rc * Math.Sin(a)));
        }
        for (int i = 0; i <= arcSegs; i++)
        {
            double a = Math.PI * 0.5 - (Math.PI * 0.5) * i / arcSegs; // 90° -> 0°
            path2d.Add((tMax - rc + rc * Math.Cos(a), zc - rc + rc * Math.Sin(a)));
        }
        path2d.Add((tMax, zEmbed));

        var path3 = new List<V3>(path2d.Count);
        foreach (var (tt, zz) in path2d) path3.Add(new V3(center.X + dir.X * tt, center.Y + dir.Y * tt, zz));
        var tube = MeshBuilder.SweepTube(path3, radius, 16, RegionKind.Handle);
        if (tube.Triangles.Count == 0) return tube;
        built = true;
        return tube;
    }
}
