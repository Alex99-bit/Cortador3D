using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Cortador3D.Models;

namespace Cortador3D.Controls;

/// <summary>Top-down 2D blueprint: silhouette, cutter wall band, flange footprint, stamp plate and embossed details with mm dimensions.</summary>
public sealed class ContourPreview : FrameworkElement
{
    private ShapeData? _shape;
    private CutterConfig? _config;
    private static readonly Brush AccentBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xA5, 0x24));
    private static readonly Brush DetailBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0xE3, 0xA3));
    private static readonly Brush SlateBrush = new SolidColorBrush(Color.FromRgb(0x4B, 0x55, 0x63));
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public void SetData(ShapeData? shape, CutterConfig? config)
    {
        _shape = shape;
        _config = config;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 20 || h < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var shape = _shape;
        var cfg = _config;
        if (shape is null || cfg is null || shape.Loops.Count == 0)
        {
            var hint = new FormattedText("Importa una imagen o un modelo 3D para ver el contorno", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 13.5, new SolidColorBrush(Color.FromRgb(0x8A, 0x8D, 0x98)), dpi);
            dc.DrawText(hint, new Point((w - hint.Width) / 2, (h - hint.Height) / 2));
            return;
        }

        double t = Math.Clamp(cfg.WallThicknessMm, 0.6, 8);
        double fw = cfg.FlangeEnabled ? Math.Clamp(cfg.FlangeWidthMm, 0, 20) : 0;
        double extra = t * 0.5 + fw;
        double overallW = shape.WidthMm + 2 * extra;
        double overallH = shape.HeightMm + 2 * extra;
        // Reserve the top strip for the stat chips and the bottom strip for the width dimension.
        double topPad = 98, bottomPad = 52;
        double availH = Math.Max(80, h - topPad - bottomPad);
        double scale = Math.Min((w - 150) / Math.Max(overallW, 1), (availH - 24) / Math.Max(overallH, 1));
        scale = Math.Max(scale, 0.4);
        var center = new Point(w / 2, topPad + availH / 2);
        Point ToScreen(V2 p) => new(center.X + p.X * scale, center.Y - p.Y * scale);

        // Dotted 10 mm reference grid.
        double step = 10 * scale;
        if (step < 14) step = 20 * scale;
        var gridBrush = new SolidColorBrush(Color.FromArgb(20, 255, 255, 255));
        var gridPen = new Pen(gridBrush, 1) { DashStyle = new DashStyle(new double[] { 2, 5 }, 0) };
        int nx = (int)Math.Ceiling(w / step), ny = (int)Math.Ceiling(h / step);
        double gx = center.X % step, gy = center.Y % step;
        for (double x = gx; x < w; x += step) dc.DrawLine(gridPen, new Point(x, 0), new Point(x, h));
        for (double y = gy; y < h; y += step) dc.DrawLine(gridPen, new Point(0, y), new Point(w, y));
        var axisBrush = new SolidColorBrush(Color.FromArgb(34, 255, 255, 255));
        dc.DrawLine(new Pen(axisBrush, 1), new Point(center.X, 0), new Point(center.X, h));
        dc.DrawLine(new Pen(axisBrush, 1), new Point(0, center.Y), new Point(w, center.Y));

        // Silhouette geometry (even-odd handles holes automatically).
        var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var g = geo.Open())
        {
            foreach (var loop in shape.Loops)
            {
                if (loop.Points.Count < 3) continue;
                g.BeginFigure(ToScreen(loop.Points[0]), true, true);
                var pts = new List<Point>(loop.Points.Count - 1);
                for (int i = 1; i < loop.Points.Count; i++) pts.Add(ToScreen(loop.Points[i]));
                g.PolyLineTo(pts, true, true);
            }
        }
        geo.Freeze();

        if (cfg.StampEnabled)
        {
            var plateBrush = new SolidColorBrush(Color.FromArgb(150, 0x4B, 0x55, 0x63));
            dc.DrawGeometry(plateBrush, null, geo);
        }
        else
        {
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(28, 0xF5, 0xA5, 0x24)), null, geo);
        }

        // Flange footprint halo and wall band.
        var haloPen = new Pen(new SolidColorBrush(Color.FromArgb(52, 0xF5, 0xA5, 0x24)), (t + 2 * fw) * scale) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var wallPen = new Pen(new SolidColorBrush(Color.FromArgb(230, 0xF5, 0xA5, 0x24)), Math.Max(2.2, t * scale)) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        if (fw > 0) foreach (var loop in shape.Loops) dc.DrawGeometry(null, haloPen, BuildLoopGeometry(loop, ToScreen));
        foreach (var loop in shape.Loops) dc.DrawGeometry(null, wallPen, BuildLoopGeometry(loop, ToScreen));

        // Detail ridges.
        if (cfg.StampEnabled && cfg.DetailMode != DetailMode.None && shape.DetailLines.Count > 0)
        {
            var dPen = new Pen(DetailBrush, Math.Max(1.8, Math.Clamp(cfg.DetailWidthMm, 0.4, 8) * scale)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            foreach (var line in shape.DetailLines)
            {
                if (line.Count < 2) continue;
                var lg = new StreamGeometry();
                using (var g = lg.Open())
                {
                    g.BeginFigure(ToScreen(line[0]), false, false);
                    var pts = new List<Point>(line.Count - 1);
                    for (int i = 1; i < line.Count; i++) pts.Add(ToScreen(line[i]));
                    g.PolyLineTo(pts, true, true);
                }
                lg.Freeze();
                dc.DrawGeometry(null, dPen, lg);
            }
        }

        // Dimension lines (overall footprint including wall + flange).
        var dimBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA0, 0xAC));
        var dimPen = new Pen(dimBrush, 1);
        double halfOW = overallW * 0.5 * scale, halfOH = overallH * 0.5 * scale;
        double x0 = center.X - halfOW, x1 = center.X + halfOW, yTop = center.Y - halfOH, yBot = center.Y + halfOH;
        double xr = Math.Min(w - 18, x1 + 26), yb = Math.Min(h - 18, yBot + 26);
        dc.DrawLine(dimPen, new Point(x0, yBot + 4), new Point(x0, yb + 5));
        dc.DrawLine(dimPen, new Point(x1, yBot + 4), new Point(x1, yb + 5));
        dc.DrawLine(dimPen, new Point(x0, yb), new Point(x1, yb));
        DrawArrow(dc, dimBrush, new Point(x0, yb), new Point(x0 + 7, yb - 3), new Point(x0 + 7, yb + 3));
        DrawArrow(dc, dimBrush, new Point(x1, yb), new Point(x1 - 7, yb - 3), new Point(x1 - 7, yb + 3));
        var wText = new FormattedText($"{overallW:0.0} mm", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 12, new SolidColorBrush(Color.FromRgb(0xE6, 0xE1, 0xD8)), dpi);
        var wBg = new Rect((x0 + x1) / 2 - wText.Width / 2 - 7, yb - wText.Height / 2 - 2, wText.Width + 14, wText.Height + 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x17, 0x19, 0x1F)), null, wBg, 5, 5);
        dc.DrawText(wText, new Point((x0 + x1) / 2 - wText.Width / 2, yb - wText.Height / 2));

        double yt = Math.Max(18, yTop - 26);
        dc.DrawLine(dimPen, new Point(x1 + 4, yTop), new Point(xr + 5, yTop));
        dc.DrawLine(dimPen, new Point(x1 + 4, yBot), new Point(xr + 5, yBot));
        dc.DrawLine(dimPen, new Point(xr, yTop), new Point(xr, yBot));
        DrawArrow(dc, dimBrush, new Point(xr, yTop), new Point(xr - 3, yTop + 7), new Point(xr + 3, yTop + 7));
        DrawArrow(dc, dimBrush, new Point(xr, yBot), new Point(xr - 3, yBot - 7), new Point(xr + 3, yBot - 7));
        var hText = new FormattedText($"{overallH:0.0} mm", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 12, new SolidColorBrush(Color.FromRgb(0xE6, 0xE1, 0xD8)), dpi);
        var hBg = new Rect(xr - hText.Width / 2 - 7, (yTop + yBot) / 2 - hText.Height / 2 - 2, hText.Width + 14, hText.Height + 4);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x17, 0x19, 0x1F)), null, hBg, 5, 5);
        dc.DrawText(hText, new Point(xr - hText.Width / 2, (yTop + yBot) / 2 - hText.Height / 2));

        // Breadcrumb labels (below the stat chips).
        var title = new FormattedText("VISTA EN PLANTA", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 10.5, new SolidColorBrush(Color.FromRgb(0x7C, 0x80, 0x8C)), dpi);
        dc.DrawText(title, new Point(22, 58));
        var sub = new FormattedText($"Figura {shape.WidthMm:0.0} × {shape.HeightMm:0.0} mm  ·  {shape.Loops.Count(l => !l.IsHole)} pieza(s)  ·  {cfg.WallThicknessMm:0.0} mm de pared  ·  {shape.DetailLines.Count} trazo(s) de relieve", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 11.5, new SolidColorBrush(Color.FromRgb(0x8F, 0x92, 0x9D)), dpi);
        dc.DrawText(sub, new Point(22, 75));
    }

    private static StreamGeometry BuildLoopGeometry(Loop2 loop, Func<V2, Point> map)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(map(loop.Points[0]), false, true);
            var pts = new List<Point>(loop.Points.Count - 1);
            for (int i = 1; i < loop.Points.Count; i++) pts.Add(map(loop.Points[i]));
            g.PolyLineTo(pts, true, true);
        }
        geo.Freeze();
        return geo;
    }

    private static void DrawArrow(DrawingContext dc, Brush brush, Point tip, Point a, Point b)
    {
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(tip, true, true);
            g.LineTo(a, true, true);
            g.LineTo(b, true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(brush, null, geo);
    }
}
