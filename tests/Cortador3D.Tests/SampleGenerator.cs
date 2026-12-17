using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Tests;

/// <summary>Draws the bundled example images and a 3D model used for onboarding / demos.</summary>
public static class SampleGenerator
{
    private static readonly Brush White = Brushes.White;
    private static readonly Brush Cocoa = new SolidColorBrush(Color.FromRgb(0x3D, 0x26, 0x18));
    private static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(0xE9, 0xA2, 0x3B));
    private static readonly Brush Rose = new SolidColorBrush(Color.FromRgb(0xE8, 0x66, 0x77));
    private static readonly Brush Ginger = new SolidColorBrush(Color.FromRgb(0xDD, 0xA0, 0x5E));
    private static readonly Brush Cream = new SolidColorBrush(Color.FromRgb(0xFF, 0xF1, 0xD6));

    public static void GenerateAll(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Render(outDir, "estrella.png", DrawStar);
        Render(outDir, "corazon.png", DrawHeart);
        Render(outDir, "galleta.png", DrawGingerbread);
        WriteStarStl(Path.Combine(outDir, "modelo_estrella.stl"));
    }

    private static void Render(string outDir, string name, Action<DrawingContext> draw)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(White, null, new Rect(0, 0, 512, 512));
            draw(dc);
        }
        var rtb = new RenderTargetBitmap(512, 512, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(outDir, name));
        enc.Save(fs);
    }

    private static Point[] StarPoints(double cx, double cy, double outer, double inner, int count = 5, double rotationDeg = -90)
    {
        var pts = new Point[count * 2];
        for (int i = 0; i < count * 2; i++)
        {
            double a = (rotationDeg + i * 180.0 / count) * Math.PI / 180.0;
            double r = i % 2 == 0 ? outer : inner;
            pts[i] = new Point(cx + r * Math.Cos(a), cy + r * Math.Sin(a));
        }
        return pts;
    }

    private static StreamGeometry ClosedPoly(IEnumerable<Point> pts)
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
        {
            bool first = true;
            foreach (var p in pts) { if (first) { c.BeginFigure(p, true, true); first = false; } else c.LineTo(p, true, true); }
        }
        g.Freeze();
        return g;
    }

    private static void DrawStar(DrawingContext dc)
    {
        var star = ClosedPoly(StarPoints(256, 272, 212, 92));
        var outline = new Pen(Cocoa, 17) { LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(Gold, outline, star);
        // Inner soft highlight following the star at reduced scale.
        var inner = ClosedPoly(StarPoints(256, 272, 162, 71));
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb(70, 255, 245, 220)), 9) { LineJoin = PenLineJoin.Round }, inner);
        // Cute face.
        dc.DrawEllipse(Cocoa, null, new Point(216, 280), 13, 17);
        dc.DrawEllipse(Cocoa, null, new Point(296, 280), 13, 17);
        dc.DrawEllipse(Brushes.White, null, new Point(212, 274), 4.5, 5.5);
        dc.DrawEllipse(Brushes.White, null, new Point(292, 274), 4.5, 5.5);
        var smile = new StreamGeometry();
        using (var g = smile.Open())
        {
            g.BeginFigure(new Point(216, 316), false, false);
            g.QuadraticBezierTo(new Point(256, 354), new Point(296, 316), true, true);
        }
        smile.Freeze();
        dc.DrawGeometry(null, new Pen(Cocoa, 13) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, smile);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC9, 0x7C, 0x2D)), null, new Point(190, 312), 13, 8);
        dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(0xC9, 0x7C, 0x2D)), null, new Point(322, 312), 13, 8);
    }

    private static void DrawHeart(DrawingContext dc)
    {
        var heart = new StreamGeometry();
        using (var g = heart.Open())
        {
            g.BeginFigure(new Point(256, 440), true, true);
            g.BezierTo(new Point(60, 300), new Point(52, 168), new Point(138, 116), true, true);
            g.BezierTo(new Point(196, 80), new Point(244, 112), new Point(256, 160), true, true);
            g.BezierTo(new Point(268, 112), new Point(316, 80), new Point(374, 116), true, true);
            g.BezierTo(new Point(460, 168), new Point(452, 300), new Point(256, 440), true, true);
        }
        heart.Freeze();
        var outline = new Pen(new SolidColorBrush(Color.FromRgb(0x45, 0x1C, 0x2A)), 17) { LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(Rose, outline, heart);
        // Sparkle highlights.
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(90, 255, 255, 255)), null, new Point(155, 168), 28, 16);
        // Cute sleeping face.
        var facePen = new Pen(new SolidColorBrush(Color.FromRgb(0x45, 0x1C, 0x2A)), 12) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var eyeL = new StreamGeometry();
        using (var g = eyeL.Open()) { g.BeginFigure(new Point(186, 255), false, false); g.QuadraticBezierTo(new Point(210, 278), new Point(234, 255), true, true); }
        var eyeR = new StreamGeometry();
        using (var g = eyeR.Open()) { g.BeginFigure(new Point(278, 255), false, false); g.QuadraticBezierTo(new Point(302, 278), new Point(326, 255), true, true); }
        dc.DrawGeometry(null, facePen, eyeL);
        dc.DrawGeometry(null, facePen, eyeR);
        var smile = new StreamGeometry();
        using (var g = smile.Open()) { g.BeginFigure(new Point(240, 300), false, false); g.QuadraticBezierTo(new Point(256, 318), new Point(272, 300), true, true); }
        dc.DrawGeometry(null, facePen, smile);
        // Lower decorative swirls.
        var swirlPen = new Pen(Cream, 10) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var s1 = new StreamGeometry();
        using (var g = s1.Open()) { g.BeginFigure(new Point(160, 336), false, false); g.QuadraticBezierTo(new Point(210, 384), new Point(256, 392), true, true); g.QuadraticBezierTo(new Point(302, 384), new Point(352, 336), true, true); }
        dc.DrawGeometry(null, swirlPen, s1);
    }

    private static void DrawGingerbread(DrawingContext dc)
    {
        var outline = new Pen(Cocoa, 13) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        void Ellipse(double cx, double cy, double rx, double ry, double rotDeg = 0)
        {
            dc.PushTransform(new RotateTransform(rotDeg, cx, cy));
            dc.DrawEllipse(Ginger, outline, new Point(cx, cy), rx, ry);
            dc.Pop();
        }
        // Arms and legs first (overlapping strokes read as piped icing after hole filling).
        Ellipse(134, 214, 78, 27, 22);
        Ellipse(378, 214, 78, 27, -22);
        Ellipse(198, 358, 34, 82, 14);
        Ellipse(314, 358, 34, 82, -14);
        // Body with rounded corners.
        var body = new RectangleGeometry(new Rect(196, 178, 120, 182), 42, 42);
        dc.DrawGeometry(Ginger, outline, body);
        // Head.
        dc.DrawEllipse(Ginger, outline, new Point(256, 134), 80, 75);
        // Face.
        dc.DrawEllipse(Cocoa, null, new Point(229, 130), 10, 13);
        dc.DrawEllipse(Cocoa, null, new Point(283, 130), 10, 13);
        dc.DrawEllipse(Brushes.White, null, new Point(226, 126), 3.2, 3.8);
        dc.DrawEllipse(Brushes.White, null, new Point(280, 126), 3.2, 3.8);
        var smile = new StreamGeometry();
        using (var g = smile.Open()) { g.BeginFigure(new Point(230, 155), false, false); g.QuadraticBezierTo(new Point(256, 176), new Point(282, 155), true, true); }
        smile.Freeze();
        dc.DrawGeometry(null, new Pen(Cocoa, 9) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, smile);
        // Buttons.
        foreach (double y in new[] { 222.0, 262.0, 302.0 }) dc.DrawEllipse(Cocoa, null, new Point(256, y), 10.5, 10.5);
        // Icing squiggles on limbs.
        var icing = new Pen(Cream, 8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, icing, Polyline(new Point(100, 222), new Point(120, 208), new Point(134, 224), new Point(148, 204)));
        dc.DrawGeometry(null, icing, Polyline(new Point(364, 204), new Point(378, 224), new Point(392, 208), new Point(412, 222)));
        dc.DrawGeometry(null, icing, Polyline(new Point(184, 328), new Point(198, 340), new Point(204, 356), new Point(214, 370)));
        dc.DrawGeometry(null, icing, Polyline(new Point(298, 370), new Point(308, 356), new Point(314, 340), new Point(328, 328)));
        dc.DrawGeometry(null, icing, Polyline(new Point(208, 336), new Point(232, 348), new Point(256, 336), new Point(280, 348), new Point(304, 336)));
    }

    private static StreamGeometry Polyline(params Point[] pts)
    {
        var g = new StreamGeometry();
        using (var c = g.Open()) { c.BeginFigure(pts[0], false, false); c.PolyLineTo(pts.Skip(1).ToList(), true, true); }
        g.Freeze();
        return g;
    }

    private static void WriteStarStl(string path)
    {
        // A puffy 5-point star prism 56 mm across, 18 mm tall: projects into a clean star silhouette from above.
        var mesh = new MeshData();
        int n = 10;
        var outer = new double[n]; var inner = new double[n];
        double R = 28, r = 12.5;
        for (int i = 0; i < n; i++)
        {
            double a = -Math.PI / 2 + i * Math.PI / 5;
            double rr = i % 2 == 0 ? R : r;
            outer[i] = rr;
            inner[i] = rr * 0.86;
        }
        // Bottom ring z=0, mid ring z=13 (outer profile), top inset ring z=19.
        int b0 = mesh.Vertices.Count;
        for (int i = 0; i < n; i++) { double a = -Math.PI / 2 + i * Math.PI / 5; mesh.AddVertex(new V3(outer[i] * Math.Cos(a), outer[i] * Math.Sin(a), 0)); }
        int b1 = mesh.Vertices.Count;
        for (int i = 0; i < n; i++) { double a = -Math.PI / 2 + i * Math.PI / 5; mesh.AddVertex(new V3(outer[i] * Math.Cos(a), outer[i] * Math.Sin(a), 13)); }
        int b2 = mesh.Vertices.Count;
        for (int i = 0; i < n; i++) { double a = -Math.PI / 2 + i * Math.PI / 5; mesh.AddVertex(new V3(inner[i] * Math.Cos(a), inner[i] * Math.Sin(a), 19)); }
        int cb = mesh.AddVertex(new V3(0, 0, 0));
        int ct = mesh.AddVertex(new V3(0, 0, 20.5));
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            // side lower & bevel upper
            mesh.AddTriangle(b0 + i, b0 + j, b1 + j, RegionKind.Body); mesh.AddTriangle(b0 + i, b1 + j, b1 + i, RegionKind.Body);
            mesh.AddTriangle(b1 + i, b1 + j, b2 + j, RegionKind.Body); mesh.AddTriangle(b1 + i, b2 + j, b2 + i, RegionKind.Body);
            // top & bottom fans
            mesh.AddTriangle(b2 + i, b2 + j, ct, RegionKind.Body);
            mesh.AddTriangle(b0 + j, b0 + i, cb, RegionKind.Body);
        }
        mesh.EnsureOutward();
        Exporters.ExportStl(path, mesh);
    }
}
