using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Controls;

/// <summary>Little live cross-section drawing of the cutter wall, cutting edge and flange.</summary>
public sealed class ProfilePreview : FrameworkElement
{
    private CutterConfig? _config;
    private static readonly Typeface Face = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface FaceBold = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public void SetConfig(CutterConfig? config)
    {
        _config = config;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 30 || h < 20) return;
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, w, h));
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_config is null) return;
        var cfg = _config.Clone();
        List<(double D, double Z)> profile;
        try
        {
            profile = CutterBuilder.BuildProfile(cfg, new List<string>());
        }
        catch
        {
            var err = new FormattedText("Ajusta la altura del cortador", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 12, new SolidColorBrush(Color.FromRgb(0xF2, 0x6D, 0x6D)), dpi);
            dc.DrawText(err, new Point((w - err.Width) / 2, (h - err.Height) / 2));
            return;
        }
        if (profile.Count < 3) return;
        double H = profile.Max(p => p.Z);
        double dMin = profile.Min(p => p.D), dMax = profile.Max(p => p.D);
        double span = Math.Max(dMax - dMin, 0.1);
        double baseY = h - 22;
        double topY = 50;
        double scale = Math.Min((w - 140) / span, (baseY - topY) / Math.Max(H, 1));
        double cx = 26 + (w - 140) * 0.5;
        double midD = (dMin + dMax) * 0.5;
        Point Map(double d, double z) => new(cx + (d - midD) * scale, baseY - z * scale);

        // Ground line.
        var groundPen = new Pen(new SolidColorBrush(Color.FromArgb(45, 255, 255, 255)), 1) { DashStyle = new DashStyle(new double[] { 3, 4 }, 0) };
        dc.DrawLine(groundPen, new Point(18, baseY), new Point(w - 18, baseY));

        // Profile polygon.
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(Map(profile[0].D, profile[0].Z), true, true);
            var pts = new List<Point>(profile.Count - 1);
            for (int i = 1; i < profile.Count; i++) pts.Add(Map(profile[i].D, profile[i].Z));
            g.PolyLineTo(pts, true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(75, 0xF5, 0xA5, 0x24)), null, geo);
        var edgePen = new Pen(new SolidColorBrush(Color.FromRgb(0xF5, 0xA5, 0x24)), 1.8) { LineJoin = PenLineJoin.Round };
        dc.DrawGeometry(null, edgePen, geo);

        // Height dimension on the right.
        double xDim = cx + (dMax - midD) * scale + 20;
        double yTop = Map(0, H).Y, yBot = baseY;
        var dimBrush = new SolidColorBrush(Color.FromRgb(0x9C, 0xA0, 0xAC));
        var dimPen = new Pen(dimBrush, 1);
        dc.DrawLine(dimPen, new Point(xDim, yTop), new Point(xDim, yBot));
        dc.DrawLine(dimPen, new Point(xDim - 4, yTop), new Point(xDim + 4, yTop));
        dc.DrawLine(dimPen, new Point(xDim - 4, yBot), new Point(xDim + 4, yBot));
        var hText = new FormattedText($"{H:0.#} mm", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 11.5, new SolidColorBrush(Color.FromRgb(0xE6, 0xE1, 0xD8)), dpi);
        dc.DrawText(hText, new Point(Math.Max(6, Math.Min(w - hText.Width - 6, xDim + 7)), Math.Max(topY, (yTop + yBot) / 2 - hText.Height / 2)));

        // Labels.
        var title = new FormattedText("SECCIÓN DE LA PARED", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 10, new SolidColorBrush(Color.FromRgb(0x8A, 0x8E, 0x9A)), dpi);
        dc.DrawText(title, new Point(14, 9));
        string edgeLabel = cfg.EdgeStyle switch
        {
            EdgeStyle.Straight => "filo recto",
            EdgeStyle.OuterBevel => "bisel exterior",
            EdgeStyle.InnerBevel => "bisel interior",
            _ => "doble bisel"
        };
        string sub = $"Pared {cfg.WallThicknessMm:0.0} mm · {edgeLabel}" + (cfg.FlangeEnabled ? $" · reborde {cfg.FlangeWidthMm:0.0} mm" : " · sin reborde");
        var subText = new FormattedText(sub, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, 10.5, new SolidColorBrush(Color.FromRgb(0x9A, 0x9D, 0xA8)), dpi);
        dc.DrawText(subText, new Point(14, 25));

        // Cutting-edge marker.
        var cut = new FormattedText("▼ filo", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, FaceBold, 9.5, new SolidColorBrush(Color.FromRgb(0xF5, 0xA5, 0x24)), dpi);
        dc.DrawText(cut, new Point(14, baseY - cut.Height - 2));
    }
}
