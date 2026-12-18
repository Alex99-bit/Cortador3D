using Cortador3D.Models;

namespace Cortador3D.Services;

public static partial class ImageShapeExtractor
{
    /// <summary>Extracts embossed detail centre lines from the pixels inside the eroded silhouette.</summary>
    private static List<List<V2>> ExtractDetailLines(
        bool[] mask,
        double[]? lum,
        byte[]? alpha,
        int w,
        int h,
        CutterConfig cfg,
        List<string> diagnostics,
        double s0,
        double fit,
        Func<V2, V2> toFinal)
    {
        var detailLines = new List<List<V2>>();
        if (!cfg.StampEnabled || cfg.DetailMode == DetailMode.None || lum is null || alpha is null)
            return detailLines;
        try
        {
            var interior = MaskOps.FillHoles(mask, w, h);
            double marginMm = Math.Max(0, cfg.WallThicknessMm * 0.5 + cfg.DetailMarginMm);
            int marginPx = (int)Math.Round(marginMm / (s0 * fit));
            int cap = (int)(Math.Min(w, h) * 0.35);
            marginPx = Math.Clamp(marginPx, 1, Math.Max(1, cap));
            var eroded = MaskOps.Erode(interior, w, h, marginPx);
            int n = w * h;
            int interiorCount = 0;
            for (int i = 0; i < n; i++) if (eroded[i]) interiorCount++;

            DetailMode mode = cfg.DetailMode;
            if (mode == DetailMode.Auto) mode = ChooseAutoDetailMode(lum, alpha, eroded, interiorCount, n, cfg.DetailThreshold);
            var dMask = new bool[n];
            double dt = Math.Clamp(cfg.DetailThreshold, 0, 255);
            if (mode == DetailMode.DarkLines)
            {
                int dti = (int)Math.Round(dt);
                for (int i = 0; i < n; i++)
                    dMask[i] = eroded[i] && alpha[i] >= 32 && lum[i] <= dti;
            }
            else if (mode == DetailMode.EdgesSobel)
            {
                var mag = MaskOps.SobelMagnitude(lum, w, h);
                double edgeThreshold = cfg.DetailMode == DetailMode.Auto ? Math.Clamp(dt, 35, 255) : dt;
                // In automatic mode, relax the threshold a little for artwork with very soft interior edges.
                if (cfg.DetailMode == DetailMode.Auto && interiorCount > 0)
                {
                    int minPixels = Math.Max(10, (int)(interiorCount * 0.002));
                    for (int attempt = 0; attempt < 4; attempt++)
                    {
                        int c = 0;
                        for (int i = 0; i < n; i++) if (eroded[i] && mag[i] >= edgeThreshold) { c++; if (c >= minPixels) break; }
                        if (c >= minPixels || edgeThreshold <= 25) break;
                        edgeThreshold *= 0.72;
                    }
                }
                for (int i = 0; i < n; i++)
                    dMask[i] = eroded[i] && mag[i] >= edgeThreshold;
            }
            int count = 0;
            for (int i = 0; i < n; i++) if (dMask[i]) count++;
            if (count > 0)
            {
                MaskOps.RemoveSmallComponents(dMask, w, h, Math.Max(3, (int)(w * h * 0.000012)));
                bool anyLeft = false;
                for (int i = 0; i < n; i++) if (dMask[i]) { anyLeft = true; break; }
                if (anyLeft)
                {
                    var sk = MaskOps.Skeletonize(dMask, w, h);
                    var rawPaths = MaskOps.TraceSkeleton(sk, w, h, 4);
                    double detailEps = Math.Clamp(cfg.DetailSimplifyMm, 0.03, 0.8);
                    foreach (var raw in rawPaths)
                    {
                        var mm = new List<V2>(raw.Count);
                        foreach (var p in raw) mm.Add(toFinal(p));
                        mm = PolygonOps.ChaikinOpen(mm, 1);
                        mm = PolygonOps.SimplifyOpen(mm, detailEps);
                        if (mm.Count >= 2 && PolygonOps.Perimeter(mm) >= 1.2)
                            detailLines.Add(mm);
                    }
                }
                if (detailLines.Count == 0)
                    diagnostics.Add("No se encontraron líneas interiores utilizables para el relieve. Prueba a bajar el «Umbral de detalle».");
            }
            else
            {
                diagnostics.Add(cfg.DetailMode == DetailMode.Auto
                    ? "No se encontraron líneas interiores para el relieve. Prueba a bajar el «Umbral de detalle» o elige «Bordes (Sobel)»."
                    : cfg.DetailMode == DetailMode.DarkLines
                        ? "No hay líneas oscuras dentro de la figura. Prueba a subir el «Umbral de detalle» o usa «Automático» / «Bordes»."
                        : "No se detectaron bordes interiores con ese umbral. Prueba a bajar el «Umbral de detalle».");
            }
        }
        catch
        {
            diagnostics.Add("No se pudieron extraer los detalles del sello; se generará solo la placa base.");
        }
        return detailLines;
    }
}
