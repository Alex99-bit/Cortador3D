using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Tests;

internal static partial class Program
{
    private static void TestProfiles()
    {
        foreach (EdgeStyle style in Enum.GetValues<EdgeStyle>())
        foreach (FlangePosition fp in Enum.GetValues<FlangePosition>())
        foreach (bool flange in new[] { true, false })
        {
            var cfg = new CutterConfig { EdgeStyle = style, FlangePosition = fp, FlangeEnabled = flange, EdgeBevelWidthMm = 0.6 };
            var prof = CutterBuilder.BuildProfile(cfg, new List<string>());
            Assert(prof.Count >= 4, "perfil demasiado corto");
            for (int i = 0; i < prof.Count; i++)
            {
                var a = prof[i]; var b = prof[(i + 1) % prof.Count];
                Assert(Math.Abs(a.D - b.D) > 1e-6 || Math.Abs(a.Z - b.Z) > 1e-6, $"puntos duplicados en perfil {style}/{fp}/{flange}");
            }
            Assert(prof.Max(p => p.Z) <= cfg.CutHeightMm + 1e-6, "altura del perfil excede la altura");
            // Extreme offsets should keep the profile inside [-fR, fR]
            double fR = cfg.FlangeEnabled ? cfg.WallThicknessMm / 2 + cfg.FlangeWidthMm : cfg.WallThicknessMm / 2;
            Assert(prof.Min(p => p.D) >= -fR - 1e-6 && prof.Max(p => p.D) <= fR + 1e-6, "perfil fuera del ancho de reborde");
        }
        // Double bevel default should produce a thinner edge at z=0.
        var profD = CutterBuilder.BuildProfile(new CutterConfig(), new List<string>());
        var atZero = profD.Where(p => Math.Abs(p.Z) < 1e-9).Select(p => p.D).ToList();
        Assert(atZero.Count == 2 && Math.Abs(atZero[1] - atZero[0] - 0.8) < 1e-6, $"filo doble esperado 0.8mm, obtenido {string.Join(",", atZero)}");
    }

    private static void TestCircleDefault()
    {
        var cfg = new CutterConfig();
        var shape = ShapeFromLoops(Circle(40));
        var r = CutterBuilder.Build(shape, cfg);
        AssertValid(r, "círculo");
        Assert(Math.Abs(r.Stats.WidthMm - 88.0) < 0.6, $"ancho esperado ~88 (80 + 2*4 reborde), real {r.Stats.WidthMm:0.00}");
        Assert(Math.Abs(r.Stats.HeightMm - 18.0) < 0.01, $"altura esperada 18, real {r.Stats.HeightMm:0.00}");
        Assert(Math.Abs(r.Stats.BodyHeightMm - 18.0) < 0.01, "altura cuerpo");
        Console.WriteLine($"       círculo: {r.Stats.TriangleCount} tris, {r.Stats.VolumeCm3:0.##} cm³, {r.Stats.WidthMm:0.#}×{r.Stats.DepthMm:0.#}×{r.Stats.HeightMm:0.#} mm");
        Exporters.ExportStl(Path.Combine(OutDir, "circle.stl"), r.Mesh);
    }

    private static void TestFlangeOptions()
    {
        foreach (var fp in new[] { FlangePosition.Bottom, FlangePosition.Top })
        foreach (double h in new[] { 8.0, 12.0, 22.0, 40.0 })
        foreach (double ft in new[] { 0.8, 2.0, 6.0 })
        {
            var cfg = new CutterConfig { FlangePosition = fp, CutHeightMm = h, FlangeThicknessMm = ft, StampEnabled = false };
            var r = CutterBuilder.Build(ShapeFromLoops(Circle(30)), cfg);
            AssertValid(r, $"círculo fp={fp} h={h} ft={ft}");
            Assert(r.Diagnostics.All(d => !d.Contains("abierta")), "diagnóstico de malla abierta");
        }
        var noFlange = new CutterConfig { FlangeEnabled = false };
        var r2 = CutterBuilder.Build(ShapeFromLoops(Circle(30)), noFlange);
        AssertValid(r2, "sin reborde");
        Assert(Math.Abs(r2.Stats.WidthMm - 62.0) < 0.3, $"sin reborde ancho esperado 62 (60 + 2*1 de pared), real {r2.Stats.WidthMm:0.00}");
    }

    private static void TestStarHandle()
    {
        foreach (double angle in new[] { 0.0, 45.0, 90.0 })
        {
            var cfg = new CutterConfig { HandleType = HandleType.Bridge, HandleAngleDeg = angle, CutHeightMm = 20 };
            var star = Star(40, 19, 5);
            var r = CutterBuilder.Build(ShapeFromLoops(star), cfg);
            AssertValid(r, $"estrella asa {angle}");
            Assert(r.Stats.HeightMm > 26, $"el asa debe elevar la altura, real {r.Stats.HeightMm:0.0}");
            if (angle == 0) { Console.WriteLine($"       estrella+asa: {r.Stats.TriangleCount} tris, altura {r.Stats.HeightMm:0.#} mm"); Exporters.ExportStl(Path.Combine(OutDir, "star_handle.stl"), r.Mesh); }
        }
    }

    private static void TestDonutStamp()
    {
        var outer = Circle(40, 72);
        var hole = Circle(14, 48, hole: true);
        hole.ParentOuter = 0;
        hole.Recalculate();
        var shape = ShapeFromLoops(outer, hole);
        shape.DetailLines.Add(new List<V2> { new(-25, 15), new(-10, 22), new(10, 22), new(25, 15) });
        shape.DetailLines.Add(new List<V2> { new(-20, -15), new(20, -15) });
        var cfg = new CutterConfig { StampEnabled = true, FillHoles = false, DetailMode = DetailMode.DarkLines };
        var r = CutterBuilder.Build(shape, cfg);
        AssertValid(r, "donut sello");
        Assert(r.Stats.HoleCount == 1, $"se esperaba 1 hueco, hay {r.Stats.HoleCount}");
        Assert(r.Mesh.Triangles.Any(t => t.Region == RegionKind.Plate), "falta la placa");
        Assert(r.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "faltan los relieves");
        Console.WriteLine($"       donut+sello: {r.Stats.TriangleCount} tris, {r.Stats.VolumeCm3:0.##} cm³, regiones placa/relieve OK");
        Exporters.ExportStl(Path.Combine(OutDir, "donut_stamp.stl"), r.Mesh);
    }

    private static void TestStampDetails()
    {
        var shape = ShapeFromLoops(Circle(40, 72));
        for (int i = -2; i <= 2; i++)
            shape.DetailLines.Add(new List<V2> { new(-20, i * 8), new(-8, i * 8 + 4), new(8, i * 8 - 3), new(20, i * 8) });
        foreach (double recess in new[] { 2.0, 4.5, 12.0 })
        foreach (double detailH in new[] { 0.6, 1.2, 2.5 })
        {
            var cfg = new CutterConfig { StampEnabled = true, StampRecessMm = recess, DetailHeightMm = detailH, CutHeightMm = 18 };
            var r = CutterBuilder.Build(shape, cfg);
            AssertValid(r, $"sello recess={recess} detailH={detailH}");
            Assert(r.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "faltan relieves");
            var (_, max) = r.Mesh.Bounds();
            Assert(max.Z <= 18.001, "nada debe superar la altura del cortador");
            // Details must not protrude below the cutting plane
            double minDetailZ = r.Mesh.Vertices.Where((v, idx) => r.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail && (t.A == idx || t.B == idx || t.C == idx))).Min(v => v.Z);
            Assert(minDetailZ > 0.1, $"relieve demasiado bajo: z={minDetailZ:0.00}");
        }
        // Height too low should give a clear, controlled error.
        bool threw = false;
        try { CutterBuilder.Build(shape, new CutterConfig { StampEnabled = true, CutHeightMm = 4, DetailHeightMm = 2.5, StampPlateThicknessMm = 3.0 }); }
        catch (CutterBuildException ex) { threw = ex.Message.Contains("altura"); }
        Assert(threw, "altura insuficiente para sello debe lanzar error explicativo");
        Console.WriteLine("       sello: rebajes y alturas variables OK");
    }

}
