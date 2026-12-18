using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class ShapeExtractionException(string message) : Exception(message);

public sealed class BitmapData
{
    public byte[] Bgra { get; init; } = Array.Empty<byte>();
    public int Width { get; init; }
    public int Height { get; init; }
}

public static partial class ImageShapeExtractor
{
    private const int MaxWorkingSize = 1500;

    public static BitmapData LoadBitmap(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames[0];
        double maxSide = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (maxSide > MaxWorkingSize)
        {
            double scale = MaxWorkingSize / maxSide;
            var tb = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
            frame = tb;
        }
        BitmapSource bgra = frame.Format == PixelFormats.Bgra32
            ? frame
            : new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight;
        var pixels = new byte[w * h * 4];
        bgra.CopyPixels(pixels, w * 4, 0);
        return new BitmapData { Bgra = pixels, Width = w, Height = h };
    }

    /// <summary>Full image pipeline: pixels -> silhouette mask -> smooth mm contours -> optional detail centre lines.</summary>
    public static ShapeData Extract(BitmapData bmp, CutterConfig cfg, string sourceDescription = "")
    {
        int w = bmp.Width, h = bmp.Height;
        if (w < 8 || h < 8) throw new ShapeExtractionException("La imagen es demasiado pequeña.");
        var (lum, alpha) = ComputeLuminance(bmp.Bgra, w, h);
        var (mask, maskDesc) = BuildSilhouetteMask(lum, alpha, bmp.Bgra, w, h, cfg);

        int fgCount = 0; foreach (bool b in mask) if (b) fgCount++;
        if (fgCount < 16)
            throw new ShapeExtractionException("No se detectó ninguna forma. Prueba a cambiar el modo de fondo, el umbral o activa «Invertir figura».");

        return VectorizeMask(mask, lum, alpha, w, h, cfg, sourceDescription, maskDesc);
    }

    public static (double[] Lum, byte[] Alpha) ComputeLuminance(byte[] bgra, int w, int h)
    {
        int n = w * h;
        var lum = new double[n];
        var alpha = new byte[n];
        for (int i = 0; i < n; i++)
        {
            int o = i * 4;
            double b = bgra[o], g = bgra[o + 1], r = bgra[o + 2];
            lum[i] = 0.2126 * r + 0.7152 * g + 0.0722 * b;
            alpha[i] = bgra[o + 3];
        }
        return (lum, alpha);
    }

    public static (bool[] Mask, string Description) BuildSilhouetteMask(double[] lum, byte[] alpha, byte[] bgra, int w, int h, CutterConfig cfg)
    {
        int n = w * h;
        var mask = new bool[n];
        int thr = (int)Math.Round(cfg.Threshold);
        string desc;
        BackgroundMode mode = cfg.BackgroundMode;
        if (mode == BackgroundMode.Auto) mode = DetectAutomaticMode(lum, alpha, bgra, w, h);
        switch (mode)
        {
            case BackgroundMode.Alpha:
            {
                if (cfg.AutoThreshold)
                {
                    var vals = new List<byte>(n);
                    foreach (byte a in alpha) vals.Add(a);
                    thr = MaskOps.OtsuThreshold(vals);
                }
                for (int i = 0; i < n; i++) mask[i] = alpha[i] > thr;
                desc = $"transparencia (umbral {thr})";
                break;
            }
            case BackgroundMode.CornerColor:
            {
                var (bgR, bgG, bgB) = SampleCornerColor(bgra, w, h);
                var dist = new double[n];
                var histVals = new List<double>(n / 2 + 1);
                for (int i = 0; i < n; i++)
                {
                    if (alpha[i] < 16) { dist[i] = double.MaxValue; continue; }
                    int o = i * 4;
                    double dr = bgra[o + 2] - bgR, dg = bgra[o + 1] - bgG, db = bgra[o] - bgB;
                    dist[i] = Math.Sqrt(dr * dr + dg * dg + db * db);
                    if ((i & 3) == 0) histVals.Add(Math.Min(dist[i], 255.0));
                }
                if (cfg.AutoThreshold && histVals.Count > 0)
                    thr = Math.Clamp(MaskOps.OtsuThreshold(histVals, 255.0), 8, 250);
                for (int i = 0; i < n; i++)
                    mask[i] = alpha[i] >= 16 && dist[i] > thr;
                desc = $"quitar fondo (umbral {thr})";
                break;
            }
            default:
            {
                if (cfg.AutoThreshold)
                {
                    var vals = new List<byte>(n);
                    for (int i = 0; i < n; i++)
                        if (alpha[i] >= 16) vals.Add((byte)Math.Clamp((int)Math.Round(lum[i]), 0, 255));
                    thr = vals.Count > 0 ? MaskOps.OtsuThreshold(vals) : 128;
                }
                bool darkOnLight = mode == BackgroundMode.DarkOnLight;
                for (int i = 0; i < n; i++)
                {
                    bool opaque = alpha[i] >= 16;
                    bool fg = darkOnLight ? lum[i] <= thr : lum[i] > thr;
                    mask[i] = opaque && fg;
                }
                desc = $"{(darkOnLight ? "oscuro sobre claro" : "claro sobre oscuro")} (umbral {thr})";
                break;
            }
        }

        if (cfg.InvertMask)
        {
            for (int i = 0; i < n; i++)
            {
                bool opaque = mode == BackgroundMode.Alpha ? true : alpha[i] >= 16;
                mask[i] = opaque && !mask[i];
            }
        }

        int r = Math.Clamp((int)Math.Round(cfg.CleanupRadiusPx), 0, 4);
        if (r > 0) MaskOps.OpenClose(mask, w, h, r);
        return (mask, desc);
    }

    /// <summary>
    /// Heuristics for the automatic background mode (no AI, no network):
    /// 1) A significant transparent border/area → alpha channel.
    /// 2) A uniform border (white, black or any colour) → remove the sampled background colour.
    /// 3) A complex border (photo-like) → luminance Otsu, choosing the polarity from the border brightness.
    /// </summary>
    private static BackgroundMode DetectAutomaticMode(double[] lum, byte[] alpha, byte[] bgra, int w, int h)
    {
        int n = w * h;
        int transparent = 0, solid = 0;
        for (int i = 0; i < n; i++)
        {
            if (alpha[i] < 16) transparent++;
            else if (alpha[i] >= 200) solid++;
        }
        if (transparent >= n * 0.02 && solid >= n * 0.02) return BackgroundMode.Alpha;

        int band = Math.Max(2, (int)(Math.Min(w, h) * 0.03));
        long borderTotal = 0, borderOpaque = 0, count = 0, globalCount = 0;
        double sum = 0, sum2 = 0, globalSum = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                bool opaque = alpha[i] >= 16;
                if (opaque) { globalSum += lum[i]; globalCount++; }
                if (y < band || y >= h - band || x < band || x >= w - band)
                {
                    borderTotal++;
                    if (!opaque) continue;
                    borderOpaque++;
                    double l = lum[i];
                    sum += l; sum2 += l * l; count++;
                }
            }
        }
        if (borderOpaque < borderTotal * 0.6 || count == 0) return BackgroundMode.Alpha;
        double mean = sum / count;
        double std = Math.Sqrt(Math.Max(0, sum2 / count - mean * mean));
        double globalMean = globalCount > 0 ? globalSum / globalCount : mean;
        if (std <= 26.0)
        {
            // White/near-white and black/near-black borders are classic line-art backgrounds: luminance Otsu
            // gives the crispest edges there. Any other uniform colour is removed by colour distance instead.
            if (mean >= 232.0) return BackgroundMode.DarkOnLight;
            if (mean <= 24.0) return BackgroundMode.LightOnDark;
            return BackgroundMode.CornerColor;
        }
        return mean >= globalMean ? BackgroundMode.DarkOnLight : BackgroundMode.LightOnDark;
    }

    private static (double R, double G, double B) SampleCornerColor(byte[] bgra, int w, int h)
    {
        int band = Math.Max(2, (int)(Math.Min(w, h) * 0.025));
        double r = 0, g = 0, b = 0; long count = 0;
        for (int y = 0; y < h; y++)
        {
            bool inBandY = y < band || y >= h - band;
            for (int x = 0; x < w; x++)
            {
                if (!inBandY && !(x < band || x >= w - band)) continue;
                int o = (y * w + x) * 4;
                if (bgra[o + 3] < 16) continue;
                b += bgra[o]; g += bgra[o + 1]; r += bgra[o + 2]; count++;
            }
        }
        if (count == 0) return (255, 255, 255);
        return (r / count, g / count, b / count);
    }

    public static ShapeData VectorizeMask(bool[] mask, double[]? lum, byte[]? alpha, int w, int h, CutterConfig cfg,
        string sourceDescription, string maskDesc)
    {
        var diagnostics = new List<string>();
        var silhouette = cfg.FillHoles ? MaskOps.FillHoles(mask, w, h) : (bool[])mask.Clone();

        // Sub-pixel marching squares on a lightly blurred coverage field. This removes pixel
        // staircases while keeping enough fidelity for CornerOps to detect and protect sharp corners.
        var rawLoops = ContourTracer.TraceSoft(silhouette, w, h, 0.5);
        if (rawLoops.Count == 0) throw new ShapeExtractionException("No se pudo extraer el contorno de la figura.");

        // Bounding box in pixel coordinates.
        var rawBounds = PolygonOps.Bounds(rawLoops.SelectMany(l => l));
        double minX = rawBounds.Min.X, minY = rawBounds.Min.Y, maxX = rawBounds.Max.X, maxY = rawBounds.Max.Y;
        double bw = maxX - minX, bh = maxY - minY;
        if (bw < 4 || bh < 4) throw new ShapeExtractionException("La figura detectada es demasiado pequeña. Ajusta el umbral o el modo de fondo.");
        double targetW = Math.Clamp(cfg.TargetWidthMm, 15, 300);
        double s0 = targetW / bw;
        double cx0 = (minX + maxX) * 0.5, cy0 = (minY + maxY) * 0.5;

        V2 ToMm0(V2 p) => new((p.X - cx0) * s0, (cy0 - p.Y) * s0);

        // Convert raw loops, classify by containment parity.
        var loops = new List<Loop2>(rawLoops.Count);
        foreach (var raw in rawLoops)
        {
            var pts = new List<V2>(raw.Count);
            foreach (var p in raw) pts.Add(ToMm0(p));
            var l = new Loop2 { Points = pts };
            l.Recalculate();
            if (Math.Abs(l.Area) < 0.01) continue;
            loops.Add(l);
        }
        if (loops.Count == 0) throw new ShapeExtractionException("No se pudo extraer ningún contorno válido.");

        PolygonOps.ClassifyContainment(loops);
        PolygonOps.RecomputeParents(loops);
        loops = PolygonOps.FilterLoops(loops, cfg.MinIslandAreaMm2, cfg.KeepLargestOnly, out int dropped);
        if (dropped > 0) diagnostics.Add($"{dropped} contorno(s) pequeño(s) descartado(s) por área mínima.");
        if (loops.Count == 0 || !loops.Any(l => !l.IsHole))
            throw new ShapeExtractionException("La figura es demasiado pequeña o fina para el tamaño indicado. Aumenta el tamaño, baja el área mínima o reduce el suavizado.");

        // Smooth + simplify each loop with corner preservation and an optional vertex budget.
        int smoothing = Math.Clamp((int)Math.Round(cfg.SmoothingLevel), 0, 4);
        // Automatic detail aims for a resolution-independent chord error (in mm), controlled by the
        // user's max-error/quality slider (legacy SimplifyToleranceMm field).
        double autoTolerance = Math.Clamp(cfg.SimplifyToleranceMm, 0.005, 0.3);
        int? vertexBudget = cfg.AutoContourDetail
            ? null
            : (int)Math.Clamp(Math.Round(cfg.ContourMaxVertices), 12, 5000);
        foreach (var l in loops)
        {
            var pts = ContourOps.SmoothSimplifyClosed(l.Points, smoothing, cfg.PreserveCorners,
                autoTolerance, vertexBudget);
            pts = PolygonOps.RemoveConsecutiveDuplicates(pts, true);
            if (pts.Count < 3)
                pts = PolygonOps.RemoveConsecutiveDuplicates(l.Points, true);
            l.Points = pts;
            l.Recalculate();
        }
        int totalVertices = loops.Sum(l => l.Points.Count);
        diagnostics.Add($"Contorno vectorizado: {loops.Count} bucle(s), {totalVertices} vértice(s) ({(vertexBudget.HasValue ? $"máximo {vertexBudget} por contorno" : $"detalle automático, error ≤ {autoTolerance:0.###} mm")}).");


        // Final exact re-fit to target width, centred on the origin.
        var fitBounds = PolygonOps.LoopBounds(loops);
        double fMinX = fitBounds.Min.X, fMinY = fitBounds.Min.Y, fMaxX = fitBounds.Max.X, fMaxY = fitBounds.Max.Y;
        double fw = fMaxX - fMinX;
        if (fw < 1e-6) throw new ShapeExtractionException("El contorno obtenido es degenerado.");
        double fit = targetW / fw;
        var fitCenter = new V2((fMinX + fMaxX) * 0.5, (fMinY + fMaxY) * 0.5);
        foreach (var l in loops)
        {
            for (int i = 0; i < l.Points.Count; i++) l.Points[i] = (l.Points[i] - fitCenter) * fit;
            l.Recalculate();
            if (l.Area < 0) l.Points.Reverse();
            l.Recalculate();
        }
        PolygonOps.RecomputeParents(loops);

        V2 ToFinal(V2 px)
        {
            var mm = ToMm0(px);
            return (mm - fitCenter) * fit;
        }

        // Detail centre lines from the original pixels (inside the eroded silhouette only).
        var detailLines = ExtractDetailLines(mask, lum, alpha, w, h, cfg, diagnostics, s0, fit, ToFinal);

        // Final bounds from loops.
        var bounds = PolygonOps.LoopBounds(loops);

        return new ShapeData
        {
            Loops = loops,
            DetailLines = detailLines,
            WidthMm = bounds.Max.X - bounds.Min.X,
            HeightMm = bounds.Max.Y - bounds.Min.Y,
            SourceDescription = string.IsNullOrEmpty(sourceDescription) ? maskDesc : sourceDescription,
            Diagnostics = diagnostics
        };
    }

    /// <summary>
    /// Automatic relief source. Thin dark linework (colouring-page style) is best captured by thresholding dark
    /// pixels; solid dark shapes, transparent icons and colour artwork are far better captured by Sobel edges.
    /// The coverage of dark pixels inside the eroded silhouette cleanly separates both cases.
    /// </summary>
    private static DetailMode ChooseAutoDetailMode(double[] lum, byte[] alpha, bool[] eroded, int interiorCount, int n, double threshold)
    {
        if (interiorCount <= 0) return DetailMode.DarkLines;
        int dt = (int)Math.Round(Math.Clamp(threshold, 0, 255));
        int darkCount = 0;
        for (int i = 0; i < n; i++)
            if (eroded[i] && alpha[i] >= 32 && lum[i] <= dt) darkCount++;
        double ratio = darkCount / (double)interiorCount;
        if (darkCount >= 8 && ratio >= 0.0012 && ratio <= 0.42) return DetailMode.DarkLines;
        return DetailMode.EdgesSobel;
    }
}
