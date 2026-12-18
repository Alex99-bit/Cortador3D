using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class TriMesh
{
    public List<V3> Vertices { get; } = new();
    public List<(int A, int B, int C)> Triangles { get; } = new();
    public string FormatName { get; set; } = "";
}

public static partial class ModelShapeExtractor
{
    public static readonly string[] SupportedExtensions = { ".stl", ".obj", ".glb" };

    public static ShapeData ExtractFromFile(string path, CutterConfig cfg)
    {
        var mesh = LoadMesh(path);
        if (mesh.Triangles.Count == 0) throw new ShapeExtractionException("El modelo 3D no contiene triángulos.");
        var (mask, res, desc) = RasterizeProjection(mesh, cfg);
        int fg = 0; foreach (bool b in mask) if (b) fg++;
        if (fg < 20) throw new ShapeExtractionException("La proyección del modelo está vacía. Prueba con otro eje de proyección o revisa la escala del modelo.");
        var shape = ImageShapeExtractor.VectorizeMask(mask, null, null, res, res, cfg, desc, "proyección del modelo");
        shape.Diagnostics.Insert(0, $"Modelo {mesh.FormatName}: {mesh.Triangles.Count:N0} triángulos, {mesh.Vertices.Count:N0} vértices. Proyección {cfg.ProjectionAxis.ToDisplay()} a {res}×{res} px.");
        return shape;
    }

    public static TriMesh LoadMesh(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".stl" => LoadStl(path),
            ".obj" => LoadObj(path),
            ".glb" => LoadGlb(path),
            _ => throw new ShapeExtractionException($"Formato «{ext}» no compatible. Usa STL, OBJ o GLB.")
        };
    }

    // ------------------------------------------------------------------ projection + rasterisation
    public static (bool[] Mask, int Resolution, string Description) RasterizeProjection(TriMesh mesh, CutterConfig cfg)
    {
        int res = Math.Clamp((int)Math.Round(cfg.ModelResolution), 96, 1400);
        double ang = cfg.ModelRotationDeg * Math.PI / 180.0;
        double cos = Math.Cos(ang), sin = Math.Sin(ang);
        int n = mesh.Vertices.Count;
        var px = new double[n];
        var py = new double[n];
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < n; i++)
        {
            var v = mesh.Vertices[i];
            (double u, double w) = cfg.ProjectionAxis switch
            {
                ProjectionAxis.Z => (v.X, v.Y),
                ProjectionAxis.Y => (v.X, v.Z),
                _ => (v.Y, v.Z)
            };
            double ru = u * cos - w * sin;
            double rw = u * sin + w * cos;
            px[i] = ru; py[i] = rw;
            if (ru < minX) minX = ru; if (ru > maxX) maxX = ru;
            if (rw < minY) minY = rw; if (rw > maxY) maxY = rw;
        }
        double bw = maxX - minX, bh = maxY - minY;
        double maxDim = Math.Max(bw, bh);
        if (maxDim < 1e-12) throw new ShapeExtractionException("El modelo proyectado es degenerado (todas las vistas coinciden).");
        double pad = 8;
        double scale = (res - 2 * pad) / maxDim;
        double cx = (minX + maxX) * 0.5, cy = (minY + maxY) * 0.5;
        var sx = new double[n]; var sy = new double[n];
        for (int i = 0; i < n; i++)
        {
            sx[i] = res * 0.5 + (px[i] - cx) * scale;
            sy[i] = res * 0.5 - (py[i] - cy) * scale;
        }
        var mask = new bool[res * res];
        foreach (var (a, b, c) in mesh.Triangles)
        {
            FillTriangle(mask, res, sx[a], sy[a], sx[b], sy[b], sx[c], sy[c]);
        }
        MaskOps.ClearBorder(mask, res, res, 2);
        int closeR = res >= 700 ? 1 : 2;
        // Close pinholes between rasterised triangles, then remove isolated specks.
        var closed = MaskOps.Erode(MaskOps.Dilate(mask, res, res, closeR), res, res, closeR);
        var opened = MaskOps.Dilate(MaskOps.Erode(closed, res, res, closeR), res, res, closeR);
        Array.Copy(opened, mask, mask.Length);
        MaskOps.ClearBorder(mask, res, res, 2);
        string desc = $"Modelo {mesh.FormatName} · {cfg.ProjectionAxis.ToDisplay()}";
        return (mask, res, desc);
    }

    private static void FillTriangle(bool[] mask, int res, double x0, double y0, double x1, double y1, double x2, double y2)
    {
        double minY = Math.Min(y0, Math.Min(y1, y2));
        double maxY = Math.Max(y0, Math.Max(y1, y2));
        if (maxY < 0 || minY >= res) return;
        int yStart = Math.Max(0, (int)Math.Floor(minY));
        int yEnd = Math.Min(res - 1, (int)Math.Ceiling(maxY));
        for (int y = yStart; y <= yEnd; y++)
        {
            double yc = y + 0.5;
            int count = 0;
            double xi0 = 0, xi1 = 0;
            EdgeHit(x0, y0, x1, y1, yc, ref xi0, ref xi1, ref count);
            EdgeHit(x1, y1, x2, y2, yc, ref xi0, ref xi1, ref count);
            EdgeHit(x2, y2, x0, y0, yc, ref xi0, ref xi1, ref count);
            if (count < 2) continue;
            double xl = Math.Min(xi0, xi1), xr = Math.Max(xi0, xi1);
            int startX = Math.Max(0, (int)Math.Ceiling(xl - 0.5));
            int endX = Math.Min(res - 1, (int)Math.Floor(xr - 0.5));
            if (endX < startX)
            {
                endX = Math.Min(res - 1, (int)Math.Floor(xr - 0.5));
                startX = endX;
                if (endX < 0 || startX >= res) continue;
            }
            int row = y * res;
            for (int x = startX; x <= endX; x++) mask[row + x] = true;
        }
    }

    private static void EdgeHit(double ax, double ay, double bx, double by, double yc, ref double xi0, ref double xi1, ref int count)
    {
        if (Math.Abs(by - ay) < 1e-12) return;
        // Half-open rule avoids double counting shared vertices.
        if ((ay <= yc && yc < by) || (by <= yc && yc < ay))
        {
            double t = (yc - ay) / (by - ay);
            double x = ax + (bx - ax) * t;
            if (count == 0) xi0 = x; else if (count == 1) xi1 = x;
            count++;
        }
    }
}
