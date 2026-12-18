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
    private static void TestContourQuality()
    {
        // Smooth circle: default adaptive contour must be smooth, not polygonal, and build a valid cutter.
        var cfg = new CutterConfig { TargetWidthMm = 80, BackgroundMode = BackgroundMode.DarkOnLight, StampEnabled = false, CleanupRadiusPx = 1 };
        var bmp512 = RenderDisk(512);
        var auto = ImageShapeExtractor.Extract(bmp512, cfg, "disco 512");
        Assert(auto.Loops.Count == 1 && !auto.Loops[0].IsHole, "disco: se esperaba un contorno exterior");
        Assert(Math.Abs(auto.WidthMm - 80) < 0.1 && Math.Abs(auto.HeightMm - 80) < 0.2, $"disco: tamaño inesperado {auto.WidthMm:0.00}×{auto.HeightMm:0.00}");
        int autoVerts = auto.Loops[0].Points.Count;
        double autoErr = MaxRadialError(auto.Loops[0], 40);
        Assert(autoVerts >= 40 && autoVerts <= 400, $"disco auto: vértices inesperados {autoVerts}");
        Assert(autoErr < 0.15, $"disco auto: error radial demasiado alto {autoErr:0.000} mm");
        var autoCutter = CutterBuilder.Build(auto, cfg);
        AssertValid(autoCutter, "disco auto");
        Assert(auto.Loops[0].Points.Count > 0, "disco auto sin puntos");

        // Manual budget: lowering the budget must reduce vertices noticeably; raising it must increase fidelity.
        var lowCfg = cfg.Clone(); lowCfg.AutoContourDetail = false; lowCfg.ContourMaxVertices = 24;
        var low = ImageShapeExtractor.Extract(bmp512, lowCfg, "disco low");
        int lowVerts = low.Loops[0].Points.Count;
        Assert(lowVerts <= 30 && lowVerts < autoVerts, $"disco low: vértices {lowVerts} (auto {autoVerts})");
        var lowCutter = CutterBuilder.Build(low, lowCfg);
        AssertValid(lowCutter, "disco low");
        var highCfg = cfg.Clone(); highCfg.AutoContourDetail = false; highCfg.ContourMaxVertices = 400;
        var high = ImageShapeExtractor.Extract(bmp512, highCfg, "disco high");
        int highVerts = high.Loops[0].Points.Count;
        Assert(highVerts > autoVerts && highVerts <= 400, $"disco high: vértices {highVerts} (auto {autoVerts})");
        Assert(MaxRadialError(high.Loops[0], 40) <= autoErr + 0.02, "disco high: el error no debería empeorar");
        AssertValid(CutterBuilder.Build(high, highCfg), "disco high");

        // Resolution independence: the same shape at 256px must produce an equivalent mm contour.
        var bmp256 = RenderDisk(256);
        var small = ImageShapeExtractor.Extract(bmp256, cfg, "disco 256");
        Assert(Math.Abs(small.WidthMm - 80) < 0.1, $"disco 256: ancho {small.WidthMm:0.00}");
        Assert(MaxRadialError(small.Loops[0], 40) < 0.25, $"disco 256: error radial {MaxRadialError(small.Loops[0], 40):0.000}");
        int smallVerts = small.Loops[0].Points.Count;
        Assert(smallVerts >= autoVerts / 2 && smallVerts <= autoVerts * 2 + 20, $"disco 256: vértices {smallVerts} vs {autoVerts}");

        // Sharp star corners are protected by default and can be rounded by switching the toggle off.
        var starCfg = new CutterConfig { TargetWidthMm = 80, BackgroundMode = BackgroundMode.DarkOnLight, StampEnabled = false, CleanupRadiusPx = 0 };
        var star = ImageShapeExtractor.Extract(RenderStar(512), starCfg, "estrella");
        Assert(star.Loops.Count == 1, "estrella: se esperaba un contorno");
        double sharpTurn = MaxTurningAngleDeg(star.Loops[0]);
        Assert(sharpTurn > 70, $"estrella: las esquinas no se conservaron (giro máximo {sharpTurn:0}°)");
        // The top star tip should remain close to its expected position after scaling to 80 mm width.
        double expectedTipY = 80.0 * 0.9045 / 1.9020;
        double tipDist = star.Loops[0].Points.Min(p => (p - new V2(0, expectedTipY)).Length);
        Assert(tipDist < 0.8, $"estrella: la punta superior se redondeó demasiado ({tipDist:0.00} mm)");
        var starNoCornersCfg = starCfg.Clone(); starNoCornersCfg.PreserveCorners = false;
        var starRound = ImageShapeExtractor.Extract(RenderStar(512), starNoCornersCfg, "estrella sin esquinas");
        Assert(starRound.Loops.Count == 1, "estrella sin preservar esquinas: se esperaba un contorno");
        AssertValid(CutterBuilder.Build(star, starCfg), "estrella esquinas");
        AssertValid(CutterBuilder.Build(starRound, starNoCornersCfg), "estrella sin preservar esquinas");
        Console.WriteLine($"       contorno: disco auto {autoVerts} vért. (err {autoErr:0.000} mm), low {lowVerts}, high {highVerts}, 256px {smallVerts}; estrella giro {sharpTurn:0}°, punta a {tipDist:0.00} mm");
    }

    private static void TestAiSvgGeometry()
    {
        const string svg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="100mm" height="100mm" viewBox="0 0 100 100">
              <g id="silhouette" fill="#000" fill-rule="evenodd">
                <circle cx="50" cy="50" r="40"/>
                <circle cx="50" cy="50" r="12"/>
              </g>
              <g id="detail" fill="none" stroke="#000" stroke-width="0.6">
                <path d="M 35 35 Q 50 25 65 35"/>
                <line x1="40" y1="35" x2="60" y2="35"/>
              </g>
            </svg>
            """;
        var cfg = new CutterConfig
        {
            TargetWidthMm = 80, FillHoles = false, StampEnabled = true, CutHeightMm = 20,
            DetailMode = DetailMode.DarkLines
        };
        var shape = AiSvgShapeExtractor.Extract(svg, cfg, "svg IA", "Resumen de la IA");
        Assert(shape.Loops.Count == 2 && shape.Loops.Count(l => l.IsHole) == 1, $"SVG IA: se esperaban 2 bucles con 1 hueco, hay {shape.Loops.Count}/{shape.Loops.Count(l => l.IsHole)}");
        Assert(Math.Abs(shape.WidthMm - 80) < 0.1 && Math.Abs(shape.HeightMm - 80) < 0.2, $"SVG IA: tamaño inesperado {shape.WidthMm:0.00}×{shape.HeightMm:0.00}");
        Assert(shape.DetailLines.Count == 2, $"SVG IA: se esperaban 2 trazos de detalle, hay {shape.DetailLines.Count}");
        Assert(shape.Diagnostics.Any(d => d.Contains("Resumen de la IA")), "SVG IA: faltan diagnósticos de la IA");
        var built = CutterBuilder.Build(shape, cfg);
        AssertValid(built, "SVG IA con hueco y relieve");
        Assert(built.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "SVG IA: faltan relieves");
        Assert(built.Stats.HoleCount == 1, $"SVG IA: huecos esperados 1, hay {built.Stats.HoleCount}");

        // Holes authored by the AI in the SVG must be preserved even with the legacy FillHoles default.
        var cfgLegacy = cfg.Clone(); cfgLegacy.FillHoles = true;
        var preserved = AiSvgShapeExtractor.Extract(svg, cfgLegacy);
        Assert(preserved.Loops.Count == 2 && preserved.Loops.Count(l => l.IsHole) == 1, "SVG IA: los huecos del SVG deben conservarse");
        AssertValid(CutterBuilder.Build(preserved, cfgLegacy), "SVG IA con FillHoles heredado");

        var edgeStampShape = ShapeFromLoops(Circle(40, 128));
        edgeStampShape.DetailLines.Add(new List<V2> { new(-5, 35), new(5, 35) });
        var closeMarginCfg = new CutterConfig
        {
            StampEnabled = true, CutHeightMm = 20, DetailMode = DetailMode.DarkLines,
            DetailWidthMm = 1.2, DetailMarginMm = 0.2
        };
        var closeMarginStamp = CutterBuilder.Build(edgeStampShape, closeMarginCfg);
        Assert(closeMarginStamp.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail),
            "el relieve dentro del margen debe imprimirse");
        var wideMarginCfg = closeMarginCfg.Clone();
        wideMarginCfg.DetailMarginMm = 6;
        var wideMarginStamp = CutterBuilder.Build(edgeStampShape, wideMarginCfg);
        Assert(!wideMarginStamp.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail),
            "el margen del sello debe recortar relieves demasiado próximos a la pared");
        Assert(wideMarginStamp.Diagnostics.Any(d => d.Contains("margen")),
            "falta un diagnóstico cuando el margen elimina todos los relieves");

        const string invalidDetailSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="100mm" height="100mm" viewBox="0 0 100 100">
              <g id="silhouette"><circle cx="50" cy="50" r="40"/></g>
              <g id="detail" fill="none" stroke="#000">
                <line x1="2" y1="2" x2="8" y2="8"/>
                <line x1="40" y1="50" x2="60" y2="50"/>
              </g>
            </svg>
            """;
        var checkedDetails = AiSvgShapeExtractor.Extract(invalidDetailSvg, cfg);
        Assert(checkedDetails.DetailLines.Count == 1, $"los detalles externos deben descartarse, quedaron {checkedDetails.DetailLines.Count}");
        Assert(checkedDetails.Diagnostics.Any(d => d.Contains("fuera de la silueta")), "falta diagnóstico de detalle descartado");

        const string crossingSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" width="100mm" height="100mm" viewBox="0 0 100 100">
              <g id="silhouette"><path d="M 20 20 L 80 80 L 20 80 L 80 20 Z"/></g>
            </svg>
            """;
        bool rejectedCrossing = false;
        try { AiSvgShapeExtractor.Extract(crossingSvg, cfg); }
        catch (ShapeExtractionException) { rejectedCrossing = true; }
        Assert(rejectedCrossing, "una silueta autointersectada debe rechazarse como geometría no válida");

        var geometrySettings = new AiSettings { OpenCodeGeometryModel = "provider/vision-model" };
        Assert(geometrySettings.Clone().OpenCodeGeometryModel == "provider/vision-model",
            "el modelo OpenCode de geometría debe conservarse al clonar ajustes");

        bool threw = false;
        try { AiSvgShapeExtractor.Extract("<svg xmlns=\"http://www.w3.org/2000/svg\"><g id=\"detail\"><line x1=\"0\" y1=\"0\" x2=\"10\" y2=\"10\"/></g></svg>", cfg); }
        catch (ShapeExtractionException ex) { threw = ex.Message.Contains("silueta"); }
        Assert(threw, "SVG IA sin silueta debe lanzar error explicativo");
        Console.WriteLine($"       SVG IA: {shape.Loops.Count} bucles ({shape.Loops.Sum(l => l.Points.Count)} vért.), {shape.DetailLines.Count} detalles, malla {built.Stats.TriangleCount} tris");
    }

    private static void TestFlipStampExport()
    {
        var shape = ShapeFromLoops(Circle(40, 72));
        for (int i = -2; i <= 2; i++)
            shape.DetailLines.Add(new List<V2> { new(-20, i * 8), new(-8, i * 8 + 4), new(8, i * 8 - 3), new(20, i * 8) });
        var cfg = new CutterConfig
        {
            StampEnabled = true, StampExportUpsideDown = true, DetailMode = DetailMode.DarkLines, CutHeightMm = 20,
            StampRecessMm = 4.5, StampPlateThicknessMm = 1.6, DetailHeightMm = 1.2, HandleType = HandleType.None
        };
        var design = CutterBuilder.Build(shape, cfg);
        AssertValid(design, "sello diseño");
        Assert(design.Diagnostics.All(d => !d.Contains("soportes")), "con Exportar boca abajo y sin asa no debería avisar de soportes");

        var flipped = Exporters.ForUpsideDownPrint(design.Mesh);
        var fv = CutterBuilder.ValidateMesh(flipped);
        Assert(fv.IsValid, "sello boca abajo: malla no válida -> " + string.Join("; ", fv.Errors));
        Assert(Math.Abs(fv.VolumeCm3 - design.Validation.VolumeCm3) < 0.02, "la rotación debe conservar el volumen");
        var (dmin, dmax) = design.Mesh.Bounds();
        var (fmin, fmax) = flipped.Bounds();
        Assert(Math.Abs(fmin.Z) < 1e-6, $"el sello boca abajo debe apoyar en z=0, minZ={fmin.Z:0.###}");
        Assert(Math.Abs(fmax.Z - dmax.Z) < 1e-6, "la altura debe conservarse");
        Assert(Math.Abs((fmax.X - fmin.X) - (dmax.X - dmin.X)) < 1e-6 && Math.Abs((fmax.Y - fmin.Y) - (dmax.Y - dmin.Y)) < 1e-6, "las huellas X/Y deben conservarse");

        double? detailMaxZ = null, plateMaxZ = null, bodyMaxZ = 0;
        foreach (var t in flipped.Triangles)
        {
            foreach (int idx in new[] { t.A, t.B, t.C })
            {
                double z = flipped.Vertices[idx].Z;
                if (t.Region == RegionKind.Detail) detailMaxZ = detailMaxZ is null ? z : Math.Max(detailMaxZ.Value, z);
                else if (t.Region == RegionKind.Plate) plateMaxZ = plateMaxZ is null ? z : Math.Max(plateMaxZ.Value, z);
                else if (t.Region == RegionKind.Body) bodyMaxZ = Math.Max(bodyMaxZ.Value, z);
            }
        }
        Assert(detailMaxZ is not null && plateMaxZ is not null, "faltan regiones de placa o relieve");
        Assert(Math.Abs(bodyMaxZ!.Value - 20.0) < 0.01, $"boca abajo, el filo cortante debe quedar arriba en z=20 (cuerpo máximo z={bodyMaxZ:0.00})");
        Assert(bodyMaxZ.Value > detailMaxZ!.Value + 1.0, $"el filo debe quedar por encima del relieve (filo {bodyMaxZ:0.00}, relieve {detailMaxZ:0.00})");
        Assert(detailMaxZ.Value > plateMaxZ!.Value + 0.7, $"el relieve debe sobresalir hacia arriba de la placa (relieve {detailMaxZ.Value:0.00}, placa {plateMaxZ.Value:0.00})");
        Assert(Math.Abs((detailMaxZ.Value - plateMaxZ.Value) - 1.2) < 0.05, $"el relieve debería sobresalir {cfg.DetailHeightMm} mm por encima de la placa, mide {detailMaxZ.Value - plateMaxZ.Value:0.00}");

        // The rotated mesh must also export cleanly and keep its triangle count.
        string stl = Path.Combine(OutDir, "stamp_upside_down.stl");
        Exporters.ExportStl(stl, flipped);
        var reimported = ModelShapeExtractor.LoadStl(stl);
        Assert(reimported.Triangles.Count == flipped.Triangles.Count, "STL boca abajo: número de triángulos");
        Console.WriteLine($"       boca abajo: apoyo en z=0, placa hasta z={plateMaxZ!.Value:0.##}, relieve hasta z={detailMaxZ!.Value:0.##} (sobresale {detailMaxZ.Value - plateMaxZ.Value:0.##} mm), filo arriba en z={bodyMaxZ!.Value:0.##}");

        // Orientation warning when the user disables the flip or adds a handle.
        var noFlipCfg = cfg.Clone(); noFlipCfg.StampExportUpsideDown = false;
        var noFlip = CutterBuilder.Build(shape, noFlipCfg);
        Assert(noFlip.Diagnostics.Any(d => d.Contains("soportes")), "sin invertir debe avisar de soportes");
        var handleCfg = cfg.Clone(); handleCfg.HandleType = HandleType.Bridge;
        var withHandle = CutterBuilder.Build(shape, handleCfg);
        Assert(withHandle.Diagnostics.Any(d => d.Contains("asa") && d.Contains("soportes")), "con asa debe avisar de soportes");
    }

}
