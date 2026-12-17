using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using Cortador3D.Models;

namespace Cortador3D.Services;

/// <summary>
/// Converts the SVG geometry designed by the connected AI into the same ShapeData consumed by
/// CutterBuilder. Only SVG parsing/conversion happens here; no image heuristics are applied.
/// </summary>
public static class AiSvgShapeExtractor
{
    private readonly record struct Affine(double A, double B, double C, double D, double E, double F)
    {
        public static Affine Identity => new(1, 0, 0, 1, 0, 0);
        public V2 Apply(V2 p) => new(A * p.X + C * p.Y + E, B * p.X + D * p.Y + F);
        // Returns outer(inner(p)).
        public static Affine Combine(Affine outer, Affine inner) => new(
            outer.A * inner.A + outer.C * inner.B,
            outer.B * inner.A + outer.D * inner.B,
            outer.A * inner.C + outer.C * inner.D,
            outer.B * inner.C + outer.D * inner.D,
            outer.A * inner.E + outer.C * inner.F + outer.E,
            outer.B * inner.E + outer.D * inner.F + outer.F);
    }

    public static ShapeData Extract(string svgText, CutterConfig cfg, string sourceDescription = "", string aiSummary = "")
    {
        if (string.IsNullOrWhiteSpace(svgText))
            throw new ShapeExtractionException("La IA devolvió un SVG vacío.");
        int start = svgText.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            throw new ShapeExtractionException("La salida de la IA no contiene un elemento <svg> válido.");
        int end = svgText.LastIndexOf("</svg>", StringComparison.OrdinalIgnoreCase);
        string cleaned = end > start ? svgText[start..(end + 6)] : svgText[start..];
        XDocument doc;
        try { doc = XDocument.Parse(cleaned); }
        catch (Exception ex) { throw new ShapeExtractionException("El SVG generado por la IA no es XML válido: " + ex.Message); }
        var root = doc.Root ?? throw new ShapeExtractionException("El SVG generado por la IA está vacío.");

        double vbX = 0, vbY = 0, vbW = 0, vbH = 0;
        string? viewBox = root.Attribute("viewBox")?.Value;
        if (!string.IsNullOrWhiteSpace(viewBox))
        {
            var parts = SplitNumbers(viewBox);
            if (parts.Count >= 4) { vbX = parts[0]; vbY = parts[1]; vbW = parts[2]; vbH = parts[3]; }
        }
        double? widthMm = ParseLengthMm(root.Attribute("width")?.Value);
        double? heightMm = ParseLengthMm(root.Attribute("height")?.Value);
        double sx = widthMm.HasValue && vbW > 1e-9 ? widthMm.Value / vbW
                  : (heightMm.HasValue && vbH > 1e-9 ? heightMm.Value / vbH : 1.0);
        double sy = heightMm.HasValue && vbH > 1e-9 ? heightMm.Value / vbH : sx;

        V2 MapPoint(V2 p, Affine transform)
        {
            var q = transform.Apply(p);
            return new V2((q.X - vbX) * sx, -(q.Y - vbY) * sy);
        }

        var rawLoops = new List<List<V2>>();
        var rawLines = new List<List<V2>>();
        var diagnostics = new List<string>();

        void AddGeometry(Geometry geo, Affine transform, bool detailLayer)
        {
            PathGeometry pg = geo as PathGeometry ?? PathGeometry.CreateFromGeometry(geo);
            var flat = pg.GetFlattenedPathGeometry(0.01, ToleranceType.Absolute);
            PathGeometry fpg = flat as PathGeometry ?? PathGeometry.CreateFromGeometry(flat);
            foreach (var fig in fpg.Figures)
            {
                var pts = new List<V2> { MapPoint(new V2(fig.StartPoint.X, fig.StartPoint.Y), transform) };
                foreach (var seg in fig.Segments)
                {
                    if (seg is PolyLineSegment pls)
                        foreach (var p in pls.Points) pts.Add(MapPoint(new V2(p.X, p.Y), transform));
                    else if (seg is LineSegment ls)
                        pts.Add(MapPoint(new V2(ls.Point.X, ls.Point.Y), transform));
                }
                pts = PolygonOps.RemoveConsecutiveDuplicates(pts, closed: fig.IsClosed || detailLayer);
                if (pts.Count < 2) continue;
                if (detailLayer)
                {
                    if (pts.Count >= 2)
                    {
                        if (fig.IsClosed && (pts[0] - pts[^1]).LengthSq > 1e-10) pts.Add(pts[0]);
                        rawLines.Add(pts);
                    }
                }
                else
                {
                    if (pts.Count >= 3 && !fig.IsClosed && (pts[0] - pts[^1]).LengthSq > 1e-10)
                        pts.Add(pts[0]); // close accidentally open filled path
                    if (pts.Count >= 3) rawLoops.Add(pts);
                }
            }
        }

        void Walk(XElement el, Affine parentTransform, string inheritedLayer, string? inheritedFill)
        {
            string tag = el.Name.LocalName.ToLowerInvariant();
            if (tag is "defs" or "clippath" or "mask" or "metadata" or "title" or "desc") return;
            string id = (el.Attribute("id")?.Value ?? el.Attribute("data-layer")?.Value ?? "").ToLowerInvariant();
            string layer = inheritedLayer;
            if (id.Contains("detail") || id.Contains("detalle") || id.Contains("relief") || id.Contains("relieve") ||
                id.Contains("line") || id.Contains("trazo") || id.Contains("stroke") || id.Contains("emboss"))
                layer = "detail";
            else if (id.Contains("silhouette") || id.Contains("silueta") || id.Contains("outline") ||
                     id.Contains("contorno") || id.Contains("shape") || id.Contains("forma"))
                layer = "silhouette";

            Affine transform = Affine.Combine(parentTransform, ParseTransform(el.Attribute("transform")?.Value));
            string? fill = el.Attribute("fill")?.Value ?? inheritedFill;
            bool isDetailTag = tag is "line" or "polyline";
            bool explicitStrokeOnly = string.Equals(el.Attribute("fill")?.Value, "none", StringComparison.OrdinalIgnoreCase) &&
                                      !string.IsNullOrWhiteSpace(el.Attribute("stroke")?.Value);
            bool detailLayer = layer == "detail" || explicitStrokeOnly ||
                               (layer.Length == 0 && (isDetailTag || string.Equals(fill, "none", StringComparison.OrdinalIgnoreCase)));

            if (tag is "svg" or "g" or "a")
            {
                foreach (var child in el.Elements()) Walk(child, transform, layer, fill);
                return;
            }
            if (tag == "path")
            {
                string? d = el.Attribute("d")?.Value;
                if (string.IsNullOrWhiteSpace(d)) return;
                try { AddGeometry(Geometry.Parse(d), transform, detailLayer); }
                catch (Exception ex) { diagnostics.Add($"Path SVG omitido: {ex.Message}"); }
            }
            else if (tag == "polygon" || tag == "polyline")
            {
                var nums = SplitNumbers(el.Attribute("points")?.Value ?? "");
                if (nums.Count < 4) return;
                var pts = new List<V2>();
                for (int i = 0; i + 1 < nums.Count; i += 2)
                    pts.Add(MapPoint(new V2(nums[i], nums[i + 1]), transform));
                pts = PolygonOps.RemoveConsecutiveDuplicates(pts, closed: true);
                bool asDetail = detailLayer || tag == "polyline";
                if (asDetail) { if (pts.Count >= 2) rawLines.Add(pts); }
                else if (pts.Count >= 3) rawLoops.Add(pts);
            }
            else if (tag == "rect")
            {
                double x = Num(el.Attribute("x")), y = Num(el.Attribute("y")), w = Num(el.Attribute("width")), h = Num(el.Attribute("height"));
                if (w <= 1e-9 || h <= 1e-9) return;
                var pts = new[] { new V2(x, y), new V2(x + w, y), new V2(x + w, y + h), new V2(x, y + h) }
                    .Select(p => MapPoint(p, transform)).ToList();
                if (detailLayer) { pts.Add(pts[0]); rawLines.Add(pts); }
                else rawLoops.Add(pts);
            }
            else if (tag == "circle" || tag == "ellipse")
            {
                double cx = Num(el.Attribute("cx")), cy = Num(el.Attribute("cy"));
                double rx = tag == "circle" ? Num(el.Attribute("r")) : Num(el.Attribute("rx"));
                double ry = tag == "circle" ? rx : Num(el.Attribute("ry"));
                if (rx <= 1e-9 || ry <= 1e-9) return;
                int n = Math.Clamp((int)Math.Ceiling(Math.PI * (rx + ry) * 2), 48, 256);
                var pts = new List<V2>(n);
                for (int i = 0; i < n; i++)
                {
                    double a = 2 * Math.PI * i / n;
                    pts.Add(MapPoint(new V2(cx + rx * Math.Cos(a), cy + ry * Math.Sin(a)), transform));
                }
                if (detailLayer) { pts.Add(pts[0]); rawLines.Add(pts); }
                else rawLoops.Add(pts);
            }
            else if (tag == "line")
            {
                var a = MapPoint(new V2(Num(el.Attribute("x1")), Num(el.Attribute("y1"))), transform);
                var b = MapPoint(new V2(Num(el.Attribute("x2")), Num(el.Attribute("y2"))), transform);
                rawLines.Add(new List<V2> { a, b });
            }
            else if (tag == "text")
            {
                diagnostics.Add("Se omitió un elemento <text> del SVG; la IA debe convertir las letras a paths.");
            }
        }

        Walk(root, Affine.Identity, "", null);
        if (rawLoops.Count == 0)
            throw new ShapeExtractionException("El SVG generado por la IA no contiene ninguna silueta cerrada en el grupo «silhouette».");

        var loops = new List<Loop2>();
        int invalidLoops = 0;
        foreach (var raw in rawLoops)
        {
            // Avoid feeding malformed/self-intersecting paths into offset and mesh operations.
            // The intersection check is quadratic, so reject unreasonable AI output explicitly.
            if (raw.Count > 6000 || !PolygonOps.IsSimplePolygon(raw, out _))
            {
                invalidLoops++;
                continue;
            }
            var l = new Loop2 { Points = raw };
            l.Recalculate();
            if (Math.Abs(l.Area) < 1e-4) continue;
            loops.Add(l);
        }
        if (invalidLoops > 0)
            diagnostics.Add($"{invalidLoops} contorno(s) autointersectado(s) o demasiado complejo(s) descartado(s).");
        if (loops.Count == 0)
            throw new ShapeExtractionException("El SVG de la IA no contiene contornos cerrados válidos.");

        // Normalize to TargetWidthMm, centered, preserving aspect ratio (all geometry shares the same fit).
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var l in loops)
            foreach (var p in l.Points)
            {
                if (p.X < minX) minX = p.X; if (p.X > maxX) maxX = p.X;
                if (p.Y < minY) minY = p.Y; if (p.Y > maxY) maxY = p.Y;
            }
        double bw = maxX - minX, bh = maxY - minY;
        if (bw < 1e-6 || bh < 1e-6) throw new ShapeExtractionException("La silueta del SVG es degenerada.");
        double targetW = Math.Clamp(cfg.TargetWidthMm, 15, 300);
        double fit = targetW / bw;
        var center = new V2((minX + maxX) * 0.5, (minY + maxY) * 0.5);
        V2 Fit(V2 p) => (p - center) * fit;

        foreach (var l in loops)
        {
            for (int i = 0; i < l.Points.Count; i++) l.Points[i] = Fit(l.Points[i]);
            l.Recalculate();
            if (l.Area < 0) { l.Points.Reverse(); l.Recalculate(); }
        }

        // Containment parity for holes.
        for (int i = 0; i < loops.Count; i++)
        {
            int depth = 0;
            for (int j = 0; j < loops.Count; j++)
            {
                if (i == j) continue;
                if (PolygonOps.PointInPolygon(loops[i].Points[0], loops[j].Points)) depth++;
            }
            loops[i].IsHole = depth % 2 == 1;
        }
        RecomputeParents(loops);

        double minArea = Math.Max(0, cfg.MinIslandAreaMm2);
        int dropped = 0;
        for (int i = 0; i < loops.Count; i++)
        {
            if (Math.Abs(loops[i].Area) < minArea) { loops[i].Points.Clear(); dropped++; }
        }
        loops.RemoveAll(l => l.Points.Count == 0);
        RecomputeParents(loops);
        if (cfg.KeepLargestOnly)
        {
            var largest = loops.Where(l => !l.IsHole).OrderByDescending(l => Math.Abs(l.Area)).FirstOrDefault();
            var kept = new List<Loop2>();
            if (largest is not null)
            {
                kept.Add(largest);
                foreach (var l in loops) if (l.IsHole && l.ParentOuter == loops.IndexOf(largest)) kept.Add(l);
            }
            loops = kept;
            RecomputeParents(loops);
        }
        loops.RemoveAll(l => l.IsHole && l.ParentOuter < 0);
        // Holes are explicitly authored by the AI in the SVG; they are never auto-filled.
        if (loops.Count == 0 || !loops.Any(l => !l.IsHole))
            throw new ShapeExtractionException("La geometría SVG de la IA no contiene una silueta exterior utilizable.");
        if (dropped > 0) diagnostics.Add($"{dropped} contorno(s) pequeño(s) descartado(s) por área mínima.");

        // Apply the same contour quality controls (smoothing / simplification / vertex budget) to the AI vector.
        int smoothing = Math.Clamp((int)Math.Round(cfg.SmoothingLevel), 0, 4);
        double autoTolerance = Math.Clamp(cfg.SimplifyToleranceMm, 0.005, 0.3);
        int? vertexBudget = cfg.AutoContourDetail ? null : (int)Math.Clamp(Math.Round(cfg.ContourMaxVertices), 12, 5000);
        foreach (var l in loops)
        {
            var pts = ContourOps.SmoothSimplifyClosed(l.Points, smoothing, cfg.PreserveCorners, autoTolerance, vertexBudget);
            pts = PolygonOps.RemoveConsecutiveDuplicates(pts, true);
            if (pts.Count < 3 || !PolygonOps.IsSimplePolygon(pts, out _))
            {
                diagnostics.Add("Se conservó un contorno original porque el suavizado habría creado una autointersección.");
                continue;
            }
            l.Points = pts;
            l.Recalculate();
            if (l.Area < 0) { l.Points.Reverse(); l.Recalculate(); }
        }
        RecomputeParents(loops);

        var detailLines = new List<List<V2>>();
        double detailEps = Math.Clamp(cfg.DetailSimplifyMm, 0.03, 0.8);
        bool IsInsideFilledShape(V2 p)
        {
            int containingLoops = 0;
            foreach (var loop in loops)
                if (PolygonOps.PointInPolygon(p, loop.Points)) containingLoops++;
            return containingLoops % 2 == 1;
        }
        int discardedDetails = 0;
        foreach (var raw in rawLines)
        {
            var line = new List<V2>(raw.Count);
            foreach (var p in raw) line.Add(Fit(p));
            line = PolygonOps.RemoveConsecutiveDuplicates(line, closed: false);
            if (line.Count < 2) continue;
            line = PolygonOps.SimplifyOpen(line, detailEps);
            if (line.Count < 2 || PolygonOps.Perimeter(line) < 1.2) continue;
            bool inside = true;
            for (int i = 0; i < line.Count; i++)
            {
                if (!IsInsideFilledShape(line[i]) ||
                    (i + 1 < line.Count && !IsInsideFilledShape((line[i] + line[i + 1]) * 0.5)))
                {
                    inside = false;
                    break;
                }
            }
            if (inside) detailLines.Add(line);
            else discardedDetails++;
        }
        if (discardedDetails > 0)
            diagnostics.Add($"{discardedDetails} trazo(s) de detalle fuera de la silueta o sobre huecos descartado(s).");

        double oMinX = double.MaxValue, oMinY = double.MaxValue, oMaxX = double.MinValue, oMaxY = double.MinValue;
        foreach (var l in loops)
            foreach (var p in l.Points)
            {
                if (p.X < oMinX) oMinX = p.X; if (p.X > oMaxX) oMaxX = p.X;
                if (p.Y < oMinY) oMinY = p.Y; if (p.Y > oMaxY) oMaxY = p.Y;
            }

        int totalVertices = loops.Sum(l => l.Points.Count);
        diagnostics.Add($"Geometría IA (SVG): {loops.Count} bucle(s), {totalVertices} vértice(s), {detailLines.Count} trazo(s) de relieve.");
        if (!string.IsNullOrWhiteSpace(aiSummary))
        {
            string summary = aiSummary.ReplaceLineEndings(" ").Trim();
            if (summary.Length > 400) summary = summary[..400] + "…";
            diagnostics.Insert(0, "IA: " + summary);
        }

        return new ShapeData
        {
            Loops = loops,
            DetailLines = detailLines,
            WidthMm = oMaxX - oMinX,
            HeightMm = oMaxY - oMinY,
            SourceDescription = string.IsNullOrEmpty(sourceDescription) ? "geometría IA (SVG)" : sourceDescription,
            Diagnostics = diagnostics
        };
    }

    private static void RecomputeParents(List<Loop2> loops)
    {
        for (int i = 0; i < loops.Count; i++)
        {
            if (!loops[i].IsHole) { loops[i].ParentOuter = -1; continue; }
            int best = -1; double bestArea = double.MaxValue;
            for (int j = 0; j < loops.Count; j++)
            {
                if (i == j || loops[j].IsHole || loops[j].Points.Count < 3) continue;
                double a = Math.Abs(loops[j].Area);
                if (a < bestArea && PolygonOps.PointInPolygon(loops[i].Points[0], loops[j].Points))
                { best = j; bestArea = a; }
            }
            loops[i].ParentOuter = best;
        }
    }

    private static double Num(XAttribute? attr)
    {
        if (attr is null) return 0;
        var m = Regex.Match(attr.Value, @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?");
        return m.Success && double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
    }

    private static List<double> SplitNumbers(string text)
    {
        var list = new List<double>();
        foreach (Match m in Regex.Matches(text, @"[-+]?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?"))
            if (double.TryParse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) list.Add(v);
        return list;
    }

    private static double? ParseLengthMm(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var m = Regex.Match(value.Trim(), @"^([-+]?(?:\d+\.?\d*|\.\d+))\s*([a-zA-Z%]*)$");
        if (!m.Success) return null;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return null;
        return m.Groups[2].Value.ToLowerInvariant() switch
        {
            "mm" or "" => v,
            "cm" => v * 10,
            "in" => v * 25.4,
            "pt" => v * 25.4 / 72.0,
            "pc" => v * 25.4 / 6.0,
            "px" => v * 25.4 / 96.0,
            _ => v
        };
    }

    private static Affine ParseTransform(string? text)
    {
        var result = Affine.Identity;
        if (string.IsNullOrWhiteSpace(text)) return result;
        foreach (Match m in Regex.Matches(text, @"(matrix|translate|scale|rotate)\s*\(([^)]*)\)", RegexOptions.IgnoreCase))
        {
            string fn = m.Groups[1].Value.ToLowerInvariant();
            var a = SplitNumbers(m.Groups[2].Value);
            Affine t = Affine.Identity;
            switch (fn)
            {
                case "matrix" when a.Count >= 6:
                    t = new Affine(a[0], a[1], a[2], a[3], a[4], a[5]); break;
                case "translate" when a.Count >= 1:
                    t = new Affine(1, 0, 0, 1, a[0], a.Count > 1 ? a[1] : 0); break;
                case "scale" when a.Count >= 1:
                    t = new Affine(a[0], 0, 0, a.Count > 1 ? a[1] : a[0], 0, 0); break;
                case "rotate" when a.Count >= 1:
                {
                    double rad = a[0] * Math.PI / 180.0;
                    double c = Math.Cos(rad), s = Math.Sin(rad);
                    if (a.Count >= 3)
                    {
                        t = Affine.Combine(
                            Affine.Combine(new Affine(1, 0, 0, 1, a[1], a[2]), new Affine(c, s, -s, c, 0, 0)),
                            new Affine(1, 0, 0, 1, -a[1], -a[2]));
                    }
                    else t = new Affine(c, s, -s, c, 0, 0);
                    break;
                }
            }
            result = Affine.Combine(result, t);
        }
        return result;
    }
}
