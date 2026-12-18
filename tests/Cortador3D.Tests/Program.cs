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

internal static class Program
{
    private static int _failed, _passed;
    private static readonly string OutDir = Path.Combine(Path.GetTempPath(), "cortador3d-tests");
    private static readonly string RepoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--generate-samples")
        {
            SampleGenerator.GenerateAll(args[1]);
            Console.WriteLine("Muestras generadas en " + Path.GetFullPath(args[1]));
            return 0;
        }
        Directory.CreateDirectory(OutDir);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        Run("Perfil: estilos de filo y rebordes", TestProfiles);
        Run("Barrido circular con reborde superior", TestCircleDefault);
        Run("Barrido: reborde inferior, sin reborde", TestFlangeOptions);
        Run("Estrella con asa puente", TestStarHandle);
        Run("Donut (hueco) con sello y relieve", TestDonutStamp);
        Run("Sello: líneas de relieve dentro de la placa", TestStampDetails);
        Run("Imagen sintética: silueta + detalles", TestImagePipeline);
        Run("Muestras incluidas: clásico, sello, asa y Sobel", TestSampleAssets);
        Run("Sello automático (line art, icono relleno, ilustración)", TestAutoStampModes);
        Run("Fondo automático (transparencia y fondo de color)", TestAutoBackground);
        Run("Contorno: suavidad, esquinas y presupuesto de vértices", TestContourQuality);
        Run("Geometría IA: SVG a cortador (silueta, huecos y relieve)", TestAiSvgGeometry);
        Run("Sello: exportación boca abajo sin soportes", TestFlipStampExport);
        Run("Modelo: proyección STL/OBJ/GLB", TestModelPipeline);
        Run("Exportación STL/OBJ/3MF", TestExports);
        Run("Proyecto: guardar y cargar", TestProjectRoundtrip);
        Run("Casos límite y errores controlados", TestEdgeCases);
        Console.WriteLine();
        Console.WriteLine($"RESULTADO: {_passed} correctas, {_failed} fallidas");
        return _failed == 0 ? 0 : 1;
    }

    private static void Run(string name, Action test)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            test();
            sw.Stop();
            _passed++;
            Console.WriteLine($"  OK   {name} ({sw.ElapsedMilliseconds} ms)");
        }
        catch (Exception ex)
        {
            sw.Stop();
            _failed++;
            Console.WriteLine($"  FAIL {name} ({sw.ElapsedMilliseconds} ms): {ex.Message}");
            Console.WriteLine(ex.StackTrace);
        }
    }

    private static void Assert(bool cond, string msg) { if (!cond) throw new Exception(msg); }

    private static Loop2 Circle(double r, int n = 64, double cx = 0, double cy = 0, bool hole = false)
    {
        var pts = new List<V2>();
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            pts.Add(new V2(cx + r * Math.Cos(a), cy + r * Math.Sin(a)));
        }
        var l = new Loop2 { Points = pts, IsHole = hole };
        l.Recalculate();
        return l;
    }

    private static Loop2 Star(double outer, double inner, int points = 5)
    {
        var pts = new List<V2>();
        for (int i = 0; i < points * 2; i++)
        {
            double a = Math.PI / 2 + i * Math.PI / points;
            double r = i % 2 == 0 ? outer : inner;
            pts.Add(new V2(r * Math.Cos(a), r * Math.Sin(a)));
        }
        var l = new Loop2 { Points = pts };
        l.Recalculate(); l.EnsureCcw();
        return l;
    }

    private static ShapeData ShapeFromLoops(params Loop2[] loops)
    {
        foreach (var l in loops) l.Recalculate();
        double minX = loops.Min(l => l.Min.X), maxX = loops.Max(l => l.Max.X), minY = loops.Min(l => l.Min.Y), maxY = loops.Max(l => l.Max.Y);
        return new ShapeData { Loops = loops.ToList(), WidthMm = maxX - minX, HeightMm = maxY - minY, SourceDescription = "test" };
    }

    private static void AssertValid(BuildResult r, string label)
    {
        var v = r.Validation;
        Assert(v.IsValid, $"{label}: malla no válida -> {string.Join("; ", v.Errors)} (tris={r.Mesh.Triangles.Count}, vol={v.VolumeCm3:0.###})");
        Assert(v.VolumeCm3 > 0.05, $"{label}: volumen demasiado bajo ({v.VolumeCm3})");
        Assert(r.Mesh.Triangles.Count > 20, $"{label}: muy pocos triángulos");
        Assert(r.Stats.Watertight, $"{label}: stats no marca watertight");
    }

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

    private static void TestImagePipeline()
    {
        // Synthetic line-art cookie: thick outline circle + face lines, white background.
        string imgPath = Path.Combine(OutDir, "lineart.png");
        RenderLineArt(imgPath);

        var cfg = new CutterConfig { TargetWidthMm = 80, BackgroundMode = BackgroundMode.DarkOnLight, AutoThreshold = true, FillHoles = true, StampEnabled = true, DetailMode = DetailMode.DarkLines, DetailThreshold = 100 };
        var bmp = ImageShapeExtractor.LoadBitmap(imgPath);
        var shape = ImageShapeExtractor.Extract(bmp, cfg, "lineart.png");
        Assert(shape.Loops.Count == 1 && !shape.Loops[0].IsHole, $"se esperaba 1 contorno exterior, hay {shape.Loops.Count}");
        Assert(Math.Abs(shape.WidthMm - 80) < 0.05, $"ancho esperado 80, real {shape.WidthMm:0.000}");
        Assert(Math.Abs(shape.HeightMm - 80) < 0.6, $"alto inesperado {shape.HeightMm:0.00}");
        Assert(shape.DetailLines.Count >= 2, $"se esperaban líneas de detalle, hay {shape.DetailLines.Count}");
        Console.WriteLine($"       imagen: {shape.Loops[0].Points.Count} vértices, {shape.DetailLines.Count} trazos de detalle, {shape.WidthMm:0.#}×{shape.HeightMm:0.#} mm");
        var cfgNoDetail = cfg.Clone(); cfgNoDetail.DetailMode = DetailMode.None;
        var rNoDetail = CutterBuilder.Build(shape, cfgNoDetail);
        AssertValid(rNoDetail, "sello sin relieve");
        var cfgNoStamp = cfg.Clone(); cfgNoStamp.StampEnabled = false;
        var rNoStamp = CutterBuilder.Build(shape, cfgNoStamp);
        AssertValid(rNoStamp, "cortador sin sello");
        var r = CutterBuilder.Build(shape, cfg);
        AssertValid(r, "lineart");
        Assert(r.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "el sello de la imagen no generó relieves");
        Exporters.ExportStl(Path.Combine(OutDir, "lineart_cutter.stl"), r.Mesh);

        // Alpha / transparent donut image: hole must be preserved when FillHoles=false.
        string alphaPath = Path.Combine(OutDir, "donut_alpha.png");
        RenderAlphaDonut(alphaPath);
        var cfg2 = new CutterConfig { BackgroundMode = BackgroundMode.Alpha, AutoThreshold = false, Threshold = 128, FillHoles = false, TargetWidthMm = 70, StampEnabled = false };
        var shape2 = ImageShapeExtractor.Extract(ImageShapeExtractor.LoadBitmap(alphaPath), cfg2, "donut.png");
        Assert(shape2.Loops.Count == 2, $"donut alfa: se esperaban 2 contornos, hay {shape2.Loops.Count}");
        Assert(shape2.Loops.Any(l => l.IsHole), "donut alfa: falta el hueco");
        var r2 = CutterBuilder.Build(shape2, cfg2);
        AssertValid(r2, "donut alpha");
        Exporters.ExportStl(Path.Combine(OutDir, "donut_alpha.stl"), r2.Mesh);
        Console.WriteLine($"       donut alfa: {shape2.Loops.Count} contornos, malla válida con {r2.Stats.TriangleCount} tris");
    }

    private static void RenderLineArt(string path)
    {
        int w = 512, h = 512;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            var pen = new Pen(Brushes.Black, 14);
            dc.DrawEllipse(null, pen, new Point(256, 256), 190, 190);
            // eyes
            dc.DrawEllipse(Brushes.Black, null, new Point(200, 220), 16, 20);
            dc.DrawEllipse(Brushes.Black, null, new Point(312, 220), 16, 20);
            // smile
            var geo = new StreamGeometry();
            using (var g = geo.Open()) { g.BeginFigure(new Point(170, 300), false, false); g.QuadraticBezierTo(new Point(256, 380), new Point(342, 300), true, true); }
            dc.DrawGeometry(null, new Pen(Brushes.Black, 12) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, geo);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    private static void RenderAlphaDonut(string path)
    {
        int w = 512, h = 512;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
            var geo = new CombinedGeometry(GeometryCombineMode.Exclude,
                new EllipseGeometry(new Point(256, 256), 190, 150),
                new EllipseGeometry(new Point(256, 256), 70, 50));
            dc.DrawGeometry(Brushes.DarkOrange, null, geo);
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path); enc.Save(fs);
    }

    private static void TestSampleAssets()
    {
        string dir = Path.Combine(RepoRoot, "src", "Cortador3D", "Assets", "Samples");
        foreach (string name in new[] { "estrella.png", "galleta.png", "corazon.png" })
        {
            string path = Path.Combine(dir, name);
            Assert(File.Exists(path), $"falta la muestra {name}");
            var bmp = ImageShapeExtractor.LoadBitmap(path);
            // Classic cutter (regression: star tips with flange must not fail rail validation).
            var classic = new CutterConfig();
            var shape = ImageShapeExtractor.Extract(bmp, classic, name);
            Assert(shape.Loops.Any(l => !l.IsHole), $"{name}: sin contorno exterior");
            Assert(shape.WidthMm > 79 && shape.WidthMm < 81, $"{name}: ancho inesperado {shape.WidthMm:0.00}");
            var rClassic = CutterBuilder.Build(shape, classic);
            AssertValid(rClassic, $"{name} clásico");
            // Stamp with dark-line relief.
            var stamp = new CutterConfig { StampEnabled = true, CutHeightMm = 20, DetailMode = DetailMode.DarkLines, DetailThreshold = 110 };
            var shapeStamp = ImageShapeExtractor.Extract(bmp, stamp, name);
            Assert(shapeStamp.DetailLines.Count >= 3, $"{name}: se esperaban trazos de relieve, hay {shapeStamp.DetailLines.Count}");
            var rStamp = CutterBuilder.Build(shapeStamp, stamp);
            AssertValid(rStamp, $"{name} con sello");
            Assert(rStamp.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), $"{name}: sin relieves");
        }
        // Sobel edge mode on the coloured gingerbread sample.
        var sobelCfg = new CutterConfig { StampEnabled = true, CutHeightMm = 20, DetailMode = DetailMode.EdgesSobel, DetailThreshold = 60, DetailWidthMm = 1.4, DetailSimplifyMm = 0.2 };
        var sobelShape = ImageShapeExtractor.Extract(ImageShapeExtractor.LoadBitmap(Path.Combine(dir, "galleta.png")), sobelCfg, "galleta.png");
        Assert(sobelShape.DetailLines.Count >= 3, $"Sobel: se esperaban trazos, hay {sobelShape.DetailLines.Count}");
        var rSobel = CutterBuilder.Build(sobelShape, sobelCfg);
        AssertValid(rSobel, "galleta Sobel");
        // Stamp + handle together on the star.
        var combo = new CutterConfig { StampEnabled = true, DetailMode = DetailMode.DarkLines, HandleType = HandleType.Bridge, CutHeightMm = 22 };
        var starShape = ImageShapeExtractor.Extract(ImageShapeExtractor.LoadBitmap(Path.Combine(dir, "estrella.png")), combo, "estrella.png");
        var rCombo = CutterBuilder.Build(starShape, combo);
        AssertValid(rCombo, "estrella sello+asa");
        Assert(rCombo.Mesh.Triangles.Any(t => t.Region == RegionKind.Plate) && rCombo.Mesh.Triangles.Any(t => t.Region == RegionKind.Handle), "estrella sello+asa: faltan regiones");
        Console.WriteLine($"       muestras OK · galleta sello: {sobelShape.DetailLines.Count} trazos Sobel; estrella sello+asa: {rCombo.Stats.TriangleCount} tris");
    }

    private static void TestAutoStampModes()
    {
        string dir = Path.Combine(RepoRoot, "src", "Cortador3D", "Assets", "Samples");
        // Default configuration now uses DetailMode.Auto: line-art samples must yield clean reliefs.
        foreach (string name in new[] { "estrella.png", "galleta.png", "corazon.png" })
        {
            var cfg = new CutterConfig { StampEnabled = true, CutHeightMm = 20 };
            Assert(cfg.DetailMode == DetailMode.Auto, "el modo de detalle por defecto debe ser Auto");
            var shape = ImageShapeExtractor.Extract(ImageShapeExtractor.LoadBitmap(Path.Combine(dir, name)), cfg, name);
            Assert(shape.DetailLines.Count >= 3, $"{name} Auto: se esperaban trazos de relieve, hay {shape.DetailLines.Count}");
            var r = CutterBuilder.Build(shape, cfg);
            AssertValid(r, $"{name} Auto");
            Assert(r.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), $"{name} Auto: sin relieve en la malla");
        }

        // Solid dark icon on transparent background: Auto must NOT trace a medial-axis skeleton of the filled shape.
        int w = 320, h = 320;
        var solid = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double dx = x - 160.0, dy = y - 160.0;
            if (dx * dx + dy * dy <= 118 * 118)
            {
                int o = (y * w + x) * 4;
                solid[o] = 70; solid[o + 1] = 45; solid[o + 2] = 30; solid[o + 3] = 255; // BGRA dark navy/brown
            }
        }
        var solidCfg = new CutterConfig
        {
            TargetWidthMm = 70, BackgroundMode = BackgroundMode.Alpha, AutoThreshold = false, Threshold = 128, FillHoles = false,
            CleanupRadiusPx = 0, StampEnabled = true, CutHeightMm = 20, DetailMode = DetailMode.Auto
        };
        var solidBmp = new BitmapData { Bgra = solid, Width = w, Height = h };
        var solidShape = ImageShapeExtractor.Extract(solidBmp, solidCfg, "icono relleno");
        Assert(solidShape.DetailLines.Count == 0, $"icono relleno: Auto no debe generar esqueletos internos, generó {solidShape.DetailLines.Count}");
        var solidBuild = CutterBuilder.Build(solidShape, solidCfg);
        AssertValid(solidBuild, "icono relleno Auto (solo placa)");
        Assert(!solidBuild.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "icono relleno: no debería haber relieves");

        // Dark icon with a light emblem inside: Auto must switch to Sobel edges and capture the emblem outline.
        var emblem = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double dx = x - 160.0, dy = y - 160.0;
            double r2 = dx * dx + dy * dy;
            if (r2 <= 118 * 118)
            {
                int o = (y * w + x) * 4;
                bool inner = r2 <= 48 * 48; // emblema circular claro
                emblem[o] = inner ? (byte)220 : (byte)70;
                emblem[o + 1] = inner ? (byte)240 : (byte)45;
                emblem[o + 2] = inner ? (byte)255 : (byte)30;
                emblem[o + 3] = 255;
            }
        }
        var emblemBmp = new BitmapData { Bgra = emblem, Width = w, Height = h };
        var emblemShape = ImageShapeExtractor.Extract(emblemBmp, solidCfg, "icono con emblema");
        Assert(emblemShape.DetailLines.Count >= 1, $"icono con emblema: Auto debería detectar el emblema por bordes, hay {emblemShape.DetailLines.Count} trazos");
        var emblemBuild = CutterBuilder.Build(emblemShape, solidCfg);
        AssertValid(emblemBuild, "icono con emblema Auto");
        Assert(emblemBuild.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail), "icono con emblema: faltan relieves");
        Console.WriteLine($"       Auto: icono relleno sin relieves internos; icono con emblema → {emblemShape.DetailLines.Count} trazos; muestras line-art OK");
    }

    private static void TestAutoBackground()
    {
        int w = 320, h = 320;
        // 1) Transparent PNG with a single light-coloured icon (the old dark-on-light default failed badly here).
        var transparentIcon = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            double dx = x - 160.0, dy = y - 160.0;
            if (dx * dx + dy * dy <= 115 * 115)
            {
                int o = (y * w + x) * 4;
                transparentIcon[o] = 120; transparentIcon[o + 1] = 210; transparentIcon[o + 2] = 255; transparentIcon[o + 3] = 255; // pastel naranja
            }
        }
        var cfgDefault = new CutterConfig { TargetWidthMm = 70, FillHoles = false, CleanupRadiusPx = 0 };
        Assert(cfgDefault.BackgroundMode == BackgroundMode.Auto, "el modo de fondo por defecto debe ser Auto");
        var shapeAlpha = ImageShapeExtractor.Extract(new BitmapData { Bgra = transparentIcon, Width = w, Height = h }, cfgDefault, "icono pastel transparente");
        Assert(shapeAlpha.Loops.Count == 1 && !shapeAlpha.Loops[0].IsHole, "icono transparente: se esperaba un contorno");
        Assert(Math.Abs(shapeAlpha.WidthMm - 70) < 0.2, $"icono transparente: ancho {shapeAlpha.WidthMm:0.00}");
        Assert(shapeAlpha.Loops[0].Area > 3500 && shapeAlpha.Loops[0].Area < 3950, $"icono transparente: área inesperada {shapeAlpha.Loops[0].Area:0} mm² (se esperaba ~3848)");
        AssertValid(CutterBuilder.Build(shapeAlpha, new CutterConfig { TargetWidthMm = 70, FillHoles = false, StampEnabled = false }), "icono pastel transparente");

        // 2) Opaque icon on a uniform coloured (teal) background: Auto should remove the background by colour.
        var tealBg = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            int o = (y * w + x) * 4;
            double dx = x - 160.0, dy = y - 160.0;
            bool inside = dx * dx + dy * dy <= 98 * 98;
            tealBg[o] = inside ? (byte)64 : (byte)143;   // B
            tealBg[o + 1] = inside ? (byte)180 : (byte)157; // G
            tealBg[o + 2] = inside ? (byte)244 : (byte)42;  // R
            tealBg[o + 3] = 255;
        }
        var shapeColor = ImageShapeExtractor.Extract(new BitmapData { Bgra = tealBg, Width = w, Height = h }, cfgDefault, "icono sobre fondo turquesa");
        Assert(shapeColor.Loops.Count == 1 && !shapeColor.Loops[0].IsHole, "fondo turquesa: se esperaba un contorno");
        Assert(shapeColor.Loops[0].Area > 3300 && shapeColor.Loops[0].Area < 3950, $"fondo turquesa: área inesperada {shapeColor.Loops[0].Area:0} mm²");
        AssertValid(CutterBuilder.Build(shapeColor, new CutterConfig { TargetWidthMm = 70, FillHoles = false, StampEnabled = false }), "icono sobre fondo turquesa");
        Console.WriteLine($"       Auto fondo: icono transparente {shapeAlpha.Loops[0].Area:0} mm²; fondo turquesa {shapeColor.Loops[0].Area:0} mm²");
    }

    private static BitmapData RenderDisk(int size, double radiusRatio = 0.72)
    {
        var bgra = new byte[size * size * 4];
        double c = (size - 1) * 0.5, r = size * 0.5 * radiusRatio;
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int o = (y * size + x) * 4;
            double dx = x - c, dy = y - c;
            bool fg = dx * dx + dy * dy <= r * r;
            byte v = fg ? (byte)40 : (byte)250;
            bgra[o] = v; bgra[o + 1] = v; bgra[o + 2] = v; bgra[o + 3] = 255;
        }
        return new BitmapData { Bgra = bgra, Width = size, Height = size };
    }

    private static BitmapData RenderStar(int size)
    {
        var bgra = new byte[size * size * 4];
        double c = (size - 1) * 0.5;
        double outer = size * 0.43, inner = outer * 0.44;
        var poly = new List<V2>();
        for (int i = 0; i < 10; i++)
        {
            double a = Math.PI / 2 + i * Math.PI / 5;
            double r = i % 2 == 0 ? outer : inner;
            poly.Add(new V2(c + r * Math.Cos(a), c - r * Math.Sin(a)));
        }
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            int o = (y * size + x) * 4;
            bool fg = PolygonOps.PointInPolygon(new V2(x, y), poly);
            byte v = fg ? (byte)40 : (byte)250;
            bgra[o] = v; bgra[o + 1] = v; bgra[o + 2] = v; bgra[o + 3] = 255;
        }
        return new BitmapData { Bgra = bgra, Width = size, Height = size };
    }

    private static double MaxRadialError(Loop2 loop, double radius)
    {
        double max = 0;
        foreach (var p in loop.Points)
            max = Math.Max(max, Math.Abs(p.Length - radius));
        return max;
    }

    private static double MaxTurningAngleDeg(Loop2 loop)
    {
        double max = 0;
        int n = loop.Points.Count;
        for (int i = 0; i < n; i++)
        {
            var a = loop.Points[(i - 1 + n) % n];
            var b = loop.Points[i];
            var c = loop.Points[(i + 1) % n];
            var v1 = (b - a).Normalized();
            var v2 = (c - b).Normalized();
            double ang = Math.Acos(Math.Clamp(V2.Dot(v1, v2), -1, 1)) * 180 / Math.PI;
            if (ang > max) max = ang;
        }
        return max;
    }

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

    private static void TestModelPipeline()
    {
        // UV sphere as STL source
        var mesh = new TriMesh { FormatName = "test" };
        int rings = 28, segs = 56;
        mesh.Vertices.Add(new V3(0, 0, 30));
        for (int r = 1; r < rings; r++)
        {
            double phi = Math.PI * r / rings;
            for (int s = 0; s < segs; s++)
            {
                double th = 2 * Math.PI * s / segs;
                mesh.Vertices.Add(new V3(25 * Math.Sin(phi) * Math.Cos(th), 25 * Math.Sin(phi) * Math.Sin(th), 30 * Math.Cos(phi)));
            }
        }
        mesh.Vertices.Add(new V3(0, 0, -30));
        int south = mesh.Vertices.Count - 1;
        int Idx(int r, int s) => 1 + (r - 1) * segs + ((s % segs + segs) % segs);
        for (int s = 0; s < segs; s++) mesh.Triangles.Add((0, Idx(1, s), Idx(1, s + 1)));
        for (int r = 1; r < rings - 1; r++)
            for (int s = 0; s < segs; s++)
            {
                int a = Idx(r, s), b = Idx(r, s + 1), c = Idx(r + 1, s), d = Idx(r + 1, s + 1);
                mesh.Triangles.Add((a, c, b)); mesh.Triangles.Add((b, c, d));
            }
        for (int s = 0; s < segs; s++) mesh.Triangles.Add((south, Idx(rings - 1, s + 1), Idx(rings - 1, s)));

        // Temporary mesh -> binary STL to exercise the real importer
        var tmp = new MeshData();
        foreach (var v in mesh.Vertices) tmp.AddVertex(v);
        foreach (var t in mesh.Triangles) tmp.AddTriangle(t.A, t.B, t.C, RegionKind.Body);
        string stlPath = Path.Combine(OutDir, "sphere_source.stl");
        Exporters.ExportStl(stlPath, tmp);
        var loaded = ModelShapeExtractor.LoadStl(stlPath);
        Assert(loaded.Triangles.Count == mesh.Triangles.Count, $"STL: triángulos esperados {mesh.Triangles.Count}, leídos {loaded.Triangles.Count}");

        var cfg = new CutterConfig { ProjectionAxis = ProjectionAxis.Z, ModelResolution = 320, TargetWidthMm = 75, StampEnabled = false, SmoothingLevel = 2 };
        var shape = ModelShapeExtractor.ExtractFromFile(stlPath, cfg);
        Assert(shape.Loops.Count >= 1, "modelo: sin contornos");
        Assert(Math.Abs(shape.WidthMm - 75) < 0.2, $"modelo ancho esperado 75, real {shape.WidthMm:0.00}");
        Assert(Math.Abs(shape.HeightMm - 75) < 1.5, $"esfera proyectada debería ser casi circular, alto {shape.HeightMm:0.00}");
        var cutter = CutterBuilder.Build(shape, cfg);
        AssertValid(cutter, "cutter de esfera STL");
        Exporters.ExportStl(Path.Combine(OutDir, "sphere_cutter.stl"), cutter.Mesh);

        // OBJ with simple quad
        string objPath = Path.Combine(OutDir, "diamond.obj");
        File.WriteAllText(objPath, "v 0 25 0\nv 25 0 0\nv 0 -25 0\nv -25 0 0\nf 1 2 3 4\n");
        var objShape = ModelShapeExtractor.ExtractFromFile(objPath, new CutterConfig { TargetWidthMm = 60, ModelResolution = 256, StampEnabled = false, SmoothingLevel = 1 });
        Assert(objShape.Loops.Count == 1, "OBJ: contornos");
        var rObj = CutterBuilder.Build(objShape, new CutterConfig { TargetWidthMm = 60, StampEnabled = false });
        AssertValid(rObj, "cutter OBJ rombo");

        // Minimal GLB: a single triangle (projection area should exist)
        string glbPath = Path.Combine(OutDir, "tri.glb");
        WriteMinimalGlb(glbPath);
        var glbMesh = ModelShapeExtractor.LoadGlb(glbPath);
        Assert(glbMesh.Triangles.Count == 2, $"GLB: se esperaban 2 triángulos, hay {glbMesh.Triangles.Count}");
        Console.WriteLine("       STL, OBJ y GLB importados y convertidos correctamente");
    }

    private static void WriteMinimalGlb(string path)
    {
        // A unit square made of two triangles, positions float32, indices uint16.
        byte[] bin = new byte[4 * 4 * 3 + 6 * 2]; // positions (4 vec3) + 6 uint16 indices
        float[] pos = { 0, 0, 0, 20, 0, 0, 20, 20, 0, 0, 20, 0 };
        for (int i = 0; i < 12; i++) BitConverter.GetBytes(pos[i]).CopyTo(bin, i * 4);
        ushort[] idx = { 0, 1, 2, 0, 2, 3 };
        for (int i = 0; i < 6; i++) BitConverter.GetBytes(idx[i]).CopyTo(bin, 48 + i * 2);
        string json = "{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"indices\":1}]}]," +
                      "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\",\"min\":[0,0,0],\"max\":[20,20,0]},{\"bufferView\":1,\"componentType\":5123,\"count\":6,\"type\":\"SCALAR\"}]," +
                      "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":48},{\"buffer\":0,\"byteOffset\":48,\"byteLength\":12}],\"buffers\":[{\"byteLength\":" + bin.Length + "}]}";
        var jsonBytes = System.Text.Encoding.UTF8.GetBytes(json);
        int jsonPad = (4 - jsonBytes.Length % 4) % 4;
        int binPad = (4 - bin.Length % 4) % 4;
        int total = 12 + 8 + jsonBytes.Length + jsonPad + 8 + bin.Length + binPad;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(0x46546C67); bw.Write(2); bw.Write(total);
        bw.Write(jsonBytes.Length + jsonPad); bw.Write(0x4E4F534A); bw.Write(jsonBytes); for (int i = 0; i < jsonPad; i++) bw.Write((byte)0x20);
        bw.Write(bin.Length + binPad); bw.Write(0x004E4942); bw.Write(bin); for (int i = 0; i < binPad; i++) bw.Write((byte)0);
    }

    private static void TestExports()
    {
        var r = CutterBuilder.Build(ShapeFromLoops(Circle(35)), new CutterConfig { StampEnabled = true, DetailMode = DetailMode.None });
        string stl = Path.Combine(OutDir, "export.stl");
        Exporters.ExportStl(stl, r.Mesh);
        long expected = 84 + 50L * r.Mesh.Triangles.Count;
        Assert(new FileInfo(stl).Length == expected, $"STL tamaño esperado {expected}, real {new FileInfo(stl).Length}");
        var loaded = ModelShapeExtractor.LoadStl(stl);
        Assert(loaded.Triangles.Count == r.Mesh.Triangles.Count, "STL ida y vuelta: triángulos");
        string obj = Path.Combine(OutDir, "export.obj");
        Exporters.ExportObj(obj, r.Mesh);
        Assert(File.ReadAllText(obj).Contains("\nf "), "OBJ sin caras");
        string mf = Path.Combine(OutDir, "export.3mf");
        Exporters.Export3Mf(mf, r.Mesh, "Círculo <prueba> & sello");
        using (var zip = ZipFile.OpenRead(mf))
        {
            Assert(zip.GetEntry("[Content_Types].xml") != null, "3MF sin Content_Types");
            Assert(zip.GetEntry("_rels/.rels") != null, "3MF sin rels");
            var model = zip.GetEntry("3D/3dmodel.model");
            Assert(model != null, "3MF sin modelo");
            using var sr = new StreamReader(model!.Open());
            var xml = sr.ReadToEnd();
            Assert(xml.Contains("unit=\"millimeter\""), "3MF unidad");
            Assert(xml.Contains("Círculo &lt;prueba&gt; &amp; sello"), "3MF título escapado");
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            var ns = doc.Root!.Name.Namespace;
            Assert(doc.Descendants(ns + "triangle").Count() == r.Mesh.Triangles.Count, "3MF número de triángulos");
            Assert(doc.Descendants(ns + "vertex").Count() == r.Mesh.Vertices.Count, "3MF número de vértices");
        }
        Console.WriteLine($"       STL {new FileInfo(stl).Length / 1024.0:0} KB, 3MF {new FileInfo(mf).Length / 1024.0:0} KB");
    }

    private static void TestProjectRoundtrip()
    {
        var cfg = new CutterConfig { TargetWidthMm = 93.5, CutHeightMm = 21, EdgeStyle = EdgeStyle.OuterBevel, StampEnabled = true, StampExportUpsideDown = false, DetailMode = DetailMode.EdgesSobel, HandleType = HandleType.Bridge, HandleAngleDeg = 35, BackgroundMode = BackgroundMode.Alpha };
        const string projectSvg = "<svg><g id=\"silhouette\"><circle cx=\"50\" cy=\"50\" r=\"40\"/></g></svg>";
        var project = new ProjectFile
        {
            SourceType = "image", SourcePath = @"C:\ruta\galleta.png", Config = cfg,
            GeometrySvg = projectSvg, GeometrySummary = "Geometría de prueba"
        };
        string path = Path.Combine(OutDir, "proyecto.cortador3d");
        ProjectStore.Save(path, project);
        var loaded = ProjectStore.Load(path);
        Assert(loaded.SourceType == "image" && loaded.SourcePath == project.SourcePath, "metadatos del proyecto");
        Assert(loaded.GeometrySvg == projectSvg && loaded.GeometrySummary == project.GeometrySummary,
            "el SVG editable debe conservarse en el proyecto");
        Assert(loaded.Config.TargetWidthMm == 93.5 && loaded.Config.EdgeStyle == EdgeStyle.OuterBevel && loaded.Config.DetailMode == DetailMode.EdgesSobel && loaded.Config.HandleType == HandleType.Bridge && loaded.Config.HandleAngleDeg == 35 && loaded.Config.BackgroundMode == BackgroundMode.Alpha && !loaded.Config.StampExportUpsideDown, "configuración del proyecto no coincide");
    }

    private static void TestEdgeCases()
    {
        // Empty shape should fail cleanly.
        bool threw = false;
        try { CutterBuilder.Build(new ShapeData(), new CutterConfig()); } catch (CutterBuildException) { threw = true; }
        Assert(threw, "shape vacío debe lanzar CutterBuildException");

        // Huge wall thickness on a small star should be detected (rail self-intersection) or produce a valid mesh, never an invalid one.
        var thinStar = ShapeFromLoops(Star(40, 8, 5));
        var cfg = new CutterConfig { WallThicknessMm = 4.0, FlangeEnabled = true, FlangeWidthMm = 8.0, StampEnabled = false };
        try
        {
            var r = CutterBuilder.Build(thinStar, cfg);
            AssertValid(r, "estrella fina parámetros extremos");
        }
        catch (CutterBuildException ex)
        {
            Assert(ex.Message.Length > 20, "error explicativo");
            Console.WriteLine($"       rechazo controlado: {ex.Message[..Math.Min(70, ex.Message.Length)]}...");
        }

        // AI patch partial application
        var c = new CutterConfig();
        var patch = new Dictionary<string, object?> { ["wallheightmm"] = 25.0, ["EdgeStyle"] = "OuterBevel", ["FlangeEnabled"] = "false", ["StampEnabled"] = true, ["UnknownKey"] = 123, ["HandleType"] = "Bridge" };
        var applied = c.ApplyPartial(patch);
        Assert(applied.Count == 5, $"se esperaban 5 cambios aplicados, hubo {applied.Count}: {string.Join(",", applied)}");
        Assert(c.CutHeightMm == 25 && c.EdgeStyle == EdgeStyle.OuterBevel && !c.FlangeEnabled && c.StampEnabled && c.HandleType == HandleType.Bridge, "parche IA no aplicado correctamente");

        // Empty image / no foreground -> descriptive error
        var empty = new BitmapData { Width = 64, Height = 64, Bgra = new byte[64 * 64 * 4] };
        for (int i = 0; i < 64 * 64; i++) { empty.Bgra[i * 4] = 255; empty.Bgra[i * 4 + 1] = 255; empty.Bgra[i * 4 + 2] = 255; empty.Bgra[i * 4 + 3] = 255; }
        threw = false;
        try { ImageShapeExtractor.Extract(empty, new CutterConfig()); } catch (ShapeExtractionException ex) { threw = ex.Message.Contains("forma"); }
        Assert(threw, "imagen vacía debe lanzar error explicativo");
    }
}
