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

}
