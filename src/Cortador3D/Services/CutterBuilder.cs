using Clipper2Lib;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class CutterBuildException(string message) : Exception(message);

/// <summary>Builds the complete printable cookie cutter mesh from 2D contours and the full option set.</summary>
public static class CutterBuilder
{
    public static BuildResult Build(ShapeData shape, CutterConfig cfg)
    {
        var diags = new List<string>();
        var mesh = new MeshData();

        var loops = shape.Loops.Where(l => l.Points.Count >= 3 && Math.Abs(l.Area) > 1e-4).Select(l => l.Clone()).ToList();
        if (loops.Count == 0 || !loops.Any(l => !l.IsHole))
            throw new CutterBuildException("La figura no contiene ningún contorno utilizable.");

        double H = Math.Clamp(cfg.CutHeightMm, 4, 80);
        double t = Math.Clamp(cfg.WallThicknessMm, 0.6, 8);

        // ---------- 1. Cutter body (wall + optional flange) as a single closed sweep ----------
        var profile = BuildProfile(cfg, diags);
        double dMin = profile.Min(p => p.D), dMax = profile.Max(p => p.D);
        foreach (var loop in loops)
        {
            var pts = PolygonOps.RemoveConsecutiveDuplicates(loop.Points, true);
            if (pts.Count < 3) throw new CutterBuildException("Un contorno quedó demasiado corto tras la limpieza.");
            if (PolygonOps.SignedArea(pts) < 0) pts.Reverse();
            if (!PolygonOps.IsSimplePolygon(pts, out string reason))
                throw new CutterBuildException($"No se puede generar el cortador: {reason} Aumenta el suavizado o reduce el tamaño de la figura.");
            var prepared = PrepareBodyLoop(pts, dMin, dMax, out bool adjusted, out string railError);
            if (!adjusted && !string.IsNullOrEmpty(railError)) throw new CutterBuildException(railError);
            if (adjusted) diags.Add("Se redondearon ligeramente las zonas cóncavas estrechas para que quepan la pared y el reborde.");
            if (PolygonOps.SignedArea(prepared) < 0) prepared.Reverse();
            loop.Points = prepared;
            loop.Recalculate();
            if (!MeshBuilder.SweepClosedProfile(mesh, prepared, profile, RegionKind.Body, out string sweepErr))
                throw new CutterBuildException($"No se pudo extruir el perfil del cortador: {sweepErr} Prueba a reducir el grosor de pared o el ancho del reborde.");
        }
        // ---------- 2. Stamp plate + embossed detail ridges ----------
        double effectiveRecess = 0, plateThickness = 0, detailHeight = 0;
        if (cfg.StampEnabled)
        {
            var regionPaths = BuildClipperRegion(loops);
            double overlap = Math.Min(0.35, t * 0.2);
            double plateDelta = -(t * 0.5 - overlap);
            PathsD platePaths;
            try
            {
                platePaths = Clipper.InflatePaths(regionPaths, plateDelta, JoinType.Round, EndType.Polygon, 2.0, 3, 0.05);
            }
            catch (Exception ex)
            {
                throw new CutterBuildException($"No se pudo calcular la placa del sello: {ex.Message}");
            }
            var platePolys = ClipperToPolygons(platePaths).Where(p => p.Area() > 0.4).ToList();
            if (platePolys.Count == 0)
            {
                diags.Add("La placa del sello no cabe dentro de la figura (las paredes son demasiado gruesas para este tamaño). Se generó el cortador sin sello.");
            }
            else
            {
                plateThickness = Math.Clamp(cfg.StampPlateThicknessMm, 0.6, 6);
                detailHeight = cfg.DetailMode == DetailMode.None ? 0 : Math.Clamp(cfg.DetailHeightMm, 0.2, 5);
                double required = detailHeight + plateThickness + 1.1;
                if (H < required)
                    throw new CutterBuildException($"La altura del cortador ({H:0.#} mm) es demasiado baja para el sello: necesita al menos {required:0.#} mm (relieve {detailHeight:0.#} + placa {plateThickness:0.#} + margen). Sube la altura o reduce el relieve/placa.");
                double recessMin = detailHeight + 0.4;
                double recessMax = H - plateThickness - 0.8;
                double requested = Math.Clamp(cfg.StampRecessMm, 0.5, H - 1);
                effectiveRecess = Math.Clamp(requested, recessMin, recessMax);
                if (Math.Abs(effectiveRecess - requested) > 0.05)
                    diags.Add($"Rebaje del sello ajustado a {effectiveRecess:0.##} mm para que quepa dentro de la altura del cortador.");
                MeshBuilder.ExtrudePolygons(mesh, platePolys, effectiveRecess, effectiveRecess + plateThickness, RegionKind.Plate);

                if (cfg.DetailMode != DetailMode.None && shape.DetailLines.Count > 0)
                {
                    double width = Math.Clamp(cfg.DetailWidthMm, 0.4, 8);
                    var ribbons = new PathsD();
                    int tooShort = 0;
                    foreach (var line in shape.DetailLines)
                    {
                        if (PolygonOps.Perimeter(line) < Math.Max(1.5, width * 0.75))
                        {
                            tooShort++;
                            continue;
                        }
                        var poly = PolygonOps.BuildRibbon(line, width);
                        if (poly.Count >= 3 && Math.Abs(PolygonOps.SignedArea(poly)) > 1e-4)
                        {
                            if (PolygonOps.SignedArea(poly) < 0) poly.Reverse();
                            var p = new PathD();
                            foreach (var v in poly) p.Add(new PointD(v.X, v.Y));
                            ribbons.Add(p);
                        }
                    }
                    if (ribbons.Count > 0)
                    {
                        try
                        {
                            // Keep embossed lines clear of the inner wall. The setting is measured from
                            // the plate edge; a small physical minimum avoids details touching the wall.
                            double detailMargin = Math.Max(0.15, Math.Clamp(cfg.DetailMarginMm, 0, 6));
                            var clipPaths = Clipper.InflatePaths(platePaths, -detailMargin, JoinType.Round, EndType.Polygon, 2.0, 3, 0.05);
                            var detailPaths = Clipper.Intersect(ribbons, clipPaths, FillRule.NonZero, 3);
                            var detailPolys = ClipperToPolygons(detailPaths).Where(p => p.Area() > 0.12).ToList();
                            if (detailPolys.Count > 0)
                            {
                                // Ridges protrude downwards from the plate so they emboss the dough when pressed.
                                MeshBuilder.ExtrudePolygons(mesh, detailPolys, effectiveRecess - detailHeight, effectiveRecess + 0.35, RegionKind.Detail);
                            }
                            else
                            {
                                diags.Add($"No quedó ningún trazo dentro de la placa con el margen de {detailMargin:0.##} mm; se generó el sello sin relieve.");
                            }
                        }
                        catch
                        {
                            diags.Add("No se pudo recortar el relieve contra la placa; se generó el sello solo con la placa.");
                        }
                    }
                    else if (tooShort > 0)
                    {
                        diags.Add("Todos los trazos del sello eran demasiado cortos para imprimirse; se generó solo la placa base.");
                    }
                    if (tooShort > 0)
                        diags.Add($"{tooShort} trazo(s) demasiado corto(s) para imprimirse con líneas de {width:0.##} mm; se omitieron del sello.");
                }
                else if (cfg.DetailMode != DetailMode.None)
                {
                    diags.Add("La geometría no contiene trazos de detalle para el sello; se generó solo la placa base.");
                }
            }
        }

        // Printability advice for stamps: reliefs hanging under the plate need supports when printed edge-down.
        if (cfg.StampEnabled && mesh.Triangles.Any(t => t.Region == RegionKind.Detail))
        {
            if (cfg.HandleType != HandleType.None)
                diags.Add("Sello con asa: el relieve queda bajo la placa, así que al imprimir con el asa arriba necesitará soportes. Para imprimir sin soportes, usa el sello sin asa.");
            else if (!cfg.StampExportUpsideDown)
                diags.Add("El relieve del sello se exportará con el filo hacia abajo y necesitará soportes. Activa «Exportar boca abajo» para imprimirlo sin soportes.");
        }

        // ---------- 3. Optional bridge handle ----------
        if (cfg.HandleType == HandleType.Bridge)
        {
            try
            {
                var handleMesh = BuildBridgeHandle(shape, loops, cfg, H, t, diags, out bool built);
                if (built) mesh.Append(handleMesh);
            }
            catch (Exception ex)
            {
                diags.Add($"No se pudo generar el asa: {ex.Message}");
            }
        }

        // ---------- 4. Finalise + validate ----------
        mesh = mesh.Compact();
        var validation = ValidateMesh(mesh);
        if (!validation.IsValid && validation.OpenEdges > 0)
            diags.Add($"Aviso: la malla tiene {validation.OpenEdges} arista(s) abierta(s). Revisa los parámetros.");
        var (min, max) = mesh.Bounds();

        var stats = new BuildStats
        {
            WidthMm = max.X - min.X,
            DepthMm = max.Y - min.Y,
            HeightMm = max.Z - min.Z,
            TriangleCount = mesh.Triangles.Count,
            VolumeCm3 = validation.VolumeCm3,
            ApproxWeightGrams = validation.VolumeCm3 * 1.24,
            ContourCount = loops.Count(l => !l.IsHole),
            HoleCount = loops.Count(l => l.IsHole),
            DetailLineCount = shape.DetailLines.Count,
            Watertight = validation.IsValid,
            BodyHeightMm = H
        };

        var result = new BuildResult
        {
            Mesh = mesh,
            Shape = shape,
            Diagnostics = diags,
            Stats = stats,
            Validation = validation
        };
        return result;
    }

    // ------------------------------------------------------------------ profile construction
    /// <summary>Cross-section in (lateral offset d, height z): a closed simple polygon swept around each contour.</summary>
    public static List<(double D, double Z)> BuildProfile(CutterConfig cfg, List<string> diags)
    {
        double H = Math.Clamp(cfg.CutHeightMm, 4, 80);
        double t = Math.Clamp(cfg.WallThicknessMm, 0.6, 8);
        double cwReq = Math.Max(0, cfg.EdgeBevelWidthMm);
        double chReq = Math.Max(0, cfg.EdgeBevelHeightMm);

        // Resolve bottom cutting-edge insets (exterior side is +d, interior side is -d).
        double dL0 = -t * 0.5, dR0 = t * 0.5;
        switch (cfg.EdgeStyle)
        {
            case EdgeStyle.Straight:
                break;
            case EdgeStyle.OuterBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, t - 0.3));
                dR0 = t * 0.5 - cw;
                if (cwReq - cw > 0.02) diags.Add($"Bisel exterior limitado a {cw:0.##} mm para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
            case EdgeStyle.InnerBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, t - 0.3));
                dL0 = -t * 0.5 + cw;
                if (cwReq - cw > 0.02) diags.Add($"Bisel interior limitado a {cw:0.##} mm para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
            case EdgeStyle.DoubleBevel:
            {
                double cw = Math.Min(cwReq, Math.Max(0, (t - 0.3) * 0.5));
                dL0 = -t * 0.5 + cw;
                dR0 = t * 0.5 - cw;
                if (cwReq - cw > 0.02) diags.Add($"Doble bisel limitado a {cw:0.##} mm por lado para no afinar el filo por debajo de 0,3 mm.");
                break;
            }
        }
        double ch = chReq > 0.01 ? Math.Min(chReq, H * 0.4) : 0;
        if (ch <= 0.01) { dL0 = -t * 0.5; dR0 = t * 0.5; }

        if (!cfg.FlangeEnabled)
        {
            var p = new List<(double, double)>();
            if (ch > 0.01)
            {
                p.Add((dL0, 0)); p.Add((dR0, 0)); p.Add((t * 0.5, ch));
                p.Add((t * 0.5, H)); p.Add((-t * 0.5, H)); p.Add((-t * 0.5, ch));
            }
            else
            {
                p.Add((dL0, 0)); p.Add((dR0, 0)); p.Add((t * 0.5, H)); p.Add((-t * 0.5, H));
            }
            return DedupeProfile(p);
        }

        double fw = Math.Clamp(cfg.FlangeWidthMm, 0.0, 20);
        double ft = Math.Clamp(cfg.FlangeThicknessMm, 0.4, 20);
        double fR = t * 0.5 + fw;
        var prof = new List<(double, double)>();

        // The flange always grows OUTWARDS (away from the cookie interior) so the inner cavity stays clean:
        // this preserves small convex features and keeps the stamp plate fitting the inner wall.
        if (cfg.FlangePosition == FlangePosition.Top)
        {
            double minGap = 0.5;
            double maxFt = H - (ch > 0.01 ? ch : 0) - minGap;
            if (maxFt < 0.5)
                throw new CutterBuildException("La altura del cortador es demasiado baja para el bisel y el reborde. Aumenta la altura o reduce el bisel.");
            if (ft > maxFt)
            {
                ft = maxFt;
                diags.Add($"Grosor del reborde superior ajustado a {ft:0.##} mm para dejar sitio al bisel.");
            }
            double zStep = H - ft;
            prof.Add((dL0, 0)); prof.Add((dR0, 0));
            if (ch > 0.01) prof.Add((t * 0.5, ch));
            prof.Add((t * 0.5, zStep));
            prof.Add((fR, zStep)); prof.Add((fR, H));
            prof.Add((-t * 0.5, H));
            if (ch > 0.01) prof.Add((-t * 0.5, ch));
        }
        else
        {
            ft = Math.Min(ft, H * 0.6);
            if (H - ft < 1.5) { ft = Math.Max(0.4, H - 1.5); }
            double cf = ch > 0.01 ? Math.Min(ch, ft * 0.6) : 0;
            bool exteriorChamfer = cfg.EdgeStyle is EdgeStyle.OuterBevel or EdgeStyle.DoubleBevel;
            double inset = 0;
            if (exteriorChamfer && cf > 0.01)
                inset = Math.Min(Math.Max(0, t * 0.5 - dR0), fw * 0.75);
            prof.Add((-t * 0.5, 0));
            if (inset > 0.01)
            {
                prof.Add((fR - inset, 0)); prof.Add((fR, cf)); prof.Add((fR, ft));
            }
            else
            {
                prof.Add((fR, 0)); prof.Add((fR, ft));
            }
            prof.Add((t * 0.5, ft)); prof.Add((t * 0.5, H)); prof.Add((-t * 0.5, H));
            // Closing edge runs straight down the inner wall to (-t/2, 0): the cutting cavity is unaffected.
        }
        return DedupeProfile(prof);
    }

    private static List<(double D, double Z)> DedupeProfile(List<(double D, double Z)> p)
    {
        var res = new List<(double D, double Z)>();
        foreach (var pt in p)
            if (res.Count == 0 || Math.Abs(pt.D - res[^1].D) > 1e-7 || Math.Abs(pt.Z - res[^1].Z) > 1e-7) res.Add(pt);
        if (res.Count > 1 && Math.Abs(res[0].D - res[^1].D) < 1e-7 && Math.Abs(res[0].Z - res[^1].Z) < 1e-7) res.RemoveAt(res.Count - 1);
        return res;
    }

    /// <summary>
    /// Returns a loop whose wall/flange rails are guaranteed to be simple. Very short edges next to sharp
    /// corners (common after simplifying star points) can make an offset invert itself; progressively
    /// collapsing the shortest edges fixes that with minimal shape change before giving up.
    /// </summary>
    private static List<V2> PrepareBodyLoop(List<V2> basePts, double dMin, double dMax, out bool adjusted, out string failure)
    {
        adjusted = false;
        failure = "";
        if (ValidateRails(basePts, dMin, dMax, out failure)) return basePts;
        double maxOff = Math.Max(Math.Abs(dMin), Math.Abs(dMax));
        foreach (double factor in new[] { 0.45, 0.65, 0.9, 1.2, 1.5 })
        {
            double minLen = Math.Max(0.5, maxOff * factor);
            var candidate = CollapseShortEdges(new List<V2>(basePts), minLen);
            if (candidate.Count < 6) continue;
            if (PolygonOps.SignedArea(candidate) < 0) candidate.Reverse();
            if (!PolygonOps.IsSimplePolygon(candidate, out _)) continue;
            if (ValidateRails(candidate, dMin, dMax, out _))
            {
                adjusted = true;
                failure = "";
                return candidate;
            }
        }
        // Fallback: progressively fillet/close tight concave corners. Sharp inward corners (armpits,
        // star valleys, letter joints) can make the offset rails self-intersect even after collapsing
        // short edges; a small rounded fillet is physically required for a printable manifold wall.
        // Closing with round joins rounds concave notches just enough for the flange/wall offset to
        // stay simple. Clipper returns dense arc points, so collapse micro-edges before validation.
        foreach (double factor in new[] { 0.3, 0.45, 0.6, 0.8, 1.0, 1.25, 1.5, 1.85 })
        {
            var closed = CloseConcaveCorners(basePts, maxOff * factor);
            if (closed is null || closed.Count < 6) continue;
            if (PolygonOps.SignedArea(closed) < 0) closed.Reverse();
            foreach (double simplifyFactor in new[] { 0.35, 0.55, 0.8 })
            {
                var candidate = simplifyFactor > 0
                    ? CollapseShortEdges(new List<V2>(closed), maxOff * simplifyFactor)
                    : closed;
                if (candidate.Count < 6) continue;
                if (PolygonOps.SignedArea(candidate) < 0) candidate.Reverse();
                if (!PolygonOps.IsSimplePolygon(candidate, out _)) continue;
                if (ValidateRails(candidate, dMin, dMax, out _))
                {
                    adjusted = true;
                    failure = "";
                    return candidate;
                }
            }
        }
        // Last resort: slightly inset the contour until both rails fit. This only triggers on shapes
        // where the requested wall/flange width is marginally too large for a tight notch.
        foreach (double inset in new[] { 0.1, 0.2, 0.3, 0.45, 0.6, 0.8, 1.0, 1.25, 1.5, 2.0 })
        {
            var shrunk = InsetLoop(basePts, inset);
            if (shrunk is null || shrunk.Count < 6) continue;
            if (PolygonOps.SignedArea(shrunk) < 0) shrunk.Reverse();
            if (!PolygonOps.IsSimplePolygon(shrunk, out _)) continue;
            if (ValidateRails(shrunk, dMin, dMax, out _))
            {
                adjusted = true;
                failure = "";
                return shrunk;
            }
        }
        ValidateRails(basePts, dMin, dMax, out failure);
        return basePts;
    }

    private static List<V2>? OffsetLoop(List<V2> pts, double delta)
    {
        try
        {
            var path = new PathD();
            foreach (var p in pts) path.Add(new PointD(p.X, p.Y));
            var paths = new PathsD { path };
            var offset = Clipper.InflatePaths(paths, delta, JoinType.Round, EndType.Polygon, 2.0, 3, 0.05);
            PathD? best = null;
            double bestArea = 0;
            foreach (var p in offset)
            {
                double a = Math.Abs(Clipper.Area(p));
                if (a > bestArea) { bestArea = a; best = p; }
            }
            if (best is null || best.Count < 3) return null;
            var result = new List<V2>(best.Count);
            foreach (var p in best) result.Add(new V2(p.x, p.y));
            result = PolygonOps.RemoveConsecutiveDuplicates(result, true);
            if (result.Count >= 3 && PolygonOps.SignedArea(result) < 0) result.Reverse();
            return result;
        }
        catch
        {
            return null;
        }
    }

    private static List<V2>? CloseConcaveCorners(List<V2> pts, double radius)
    {
        if (radius <= 0.05) return null;
        // Closing = dilate (+r) then erode (-r). Rounds concave corners, preserving convex silhouette.
        var dilated = OffsetLoop(pts, radius);
        if (dilated is null) return null;
        return OffsetLoop(dilated, -radius);
    }

    private static List<V2>? InsetLoop(List<V2> pts, double distance) => distance > 0.01 ? OffsetLoop(pts, -distance) : null;

    private static List<V2> CollapseShortEdges(List<V2> pts, double minLen)
    {
        int guard = 0;
        while (guard++ < 300 && pts.Count > 6)
        {
            int n = pts.Count;
            int best = -1; double shortest = double.MaxValue;
            for (int i = 0; i < n; i++)
            {
                double len = (pts[(i + 1) % n] - pts[i]).Length;
                if (len < minLen && len < shortest) { shortest = len; best = i; }
            }
            if (best < 0) break;
            int a = best, b = (best + 1) % n, prev = (best - 1 + n) % n, next = (best + 2) % n;
            double costA = Math.Abs(V2.Cross(pts[a] - pts[prev], pts[b] - pts[a]));
            double costB = Math.Abs(V2.Cross(pts[b] - pts[a], pts[next] - pts[b]));
            pts.RemoveAt(costA <= costB ? a : b);
        }
        return pts;
    }

    private static bool ValidateRails(List<V2> loop, double dMin, double dMax, out string error)
    {
        error = "";
        int N = loop.Count;
        var miters = new V2[N];
        for (int i = 0; i < N; i++)
        {
            var p = loop[i]; var pp = loop[(i - 1 + N) % N]; var pn = loop[(i + 1) % N];
            var rPrev = PolygonOps.RightNormal((p - pp).Normalized());
            var rNext = PolygonOps.RightNormal((pn - p).Normalized());
            miters[i] = PolygonOps.MiterVector(rPrev, rNext, limit: 2.4);
        }
        double centerArea = PolygonOps.SignedArea(loop);
        foreach (double d in new[] { dMin, dMax })
        {
            var rail = new List<V2>(N);
            for (int i = 0; i < N; i++) rail.Add(loop[i] + miters[i] * d);
            bool simple = PolygonOps.IsSimplePolygon(rail, out _);
            if (!simple || PolygonOps.SignedArea(rail) * Math.Sign(centerArea) <= 1e-3)
            {
                error = d >= 0
                    ? "El reborde o bisel exterior es demasiado ancho para las zonas cóncavas de la figura: se solapa consigo mismo. Reduce el ancho del reborde, aumenta el suavizado o usa una figura más simple."
                    : "El grosor de pared o el bisel interior es demasiado grande para los huecos estrechos de la figura. Reduce el grosor de pared, el bisel o aumenta el tamaño.";
                return false;
            }
        }
        return true;
    }

    // ------------------------------------------------------------------ handle
    private static MeshData BuildBridgeHandle(ShapeData shape, List<Loop2> loops, CutterConfig cfg, double H, double t, List<string> diags, out bool built)
    {
        built = false;
        var primary = loops.Where(l => !l.IsHole).OrderByDescending(l => l.Area).First();
        double angle = cfg.HandleAngleDeg * Math.PI / 180.0;
        var dir = new V2(Math.Cos(angle), Math.Sin(angle));
        // Use the centre of the full figure bounds so the handle is visually centred.
        var boundsMin = new V2(loops.Min(l => l.Min.X), loops.Min(l => l.Min.Y));
        var boundsMax = new V2(loops.Max(l => l.Max.X), loops.Max(l => l.Max.Y));
        var center = new V2((boundsMin.X + boundsMax.X) * 0.5, (boundsMin.Y + boundsMax.Y) * 0.5);
        var ts = new List<double>();
        int n = primary.Points.Count;
        for (int i = 0; i < n; i++)
        {
            var p = primary.Points[i]; var q = primary.Points[(i + 1) % n];
            var e = q - p;
            double denom = V2.Cross(dir, e);
            if (Math.Abs(denom) < 1e-12) continue;
            double tt = V2.Cross(p - center, e) / denom;
            double u = V2.Cross(p - center, dir) / denom;
            if (u >= 0 && u < 1) ts.Add(tt);
        }
        if (ts.Count < 2)
        {
            diags.Add("No se pudo colocar el asa: la línea central no corta la pared en dos puntos. Prueba otro ángulo de asa.");
            return new MeshData();
        }
        ts.Sort();
        double tMin = ts[0], tMax = ts[^1];
        double radius = Math.Clamp(cfg.HandleDiameterMm * 0.5, 1.5, 12);
        double span = tMax - tMin;
        if (span < Math.Max(18, radius * 4 + 6))
        {
            diags.Add("No se pudo colocar el asa: la figura es demasiado estrecha en esa dirección. Prueba otro ángulo o aumenta el tamaño.");
            return new MeshData();
        }
        double lift = Math.Clamp(cfg.HandleFootLiftMm, 0.3, 4.0);
        double zEmbed = H - Math.Min(lift, H * 0.5);
        double requestedTop = H + Math.Clamp(cfg.HandleHeightMm, 3, 60);
        double topZ = Math.Max(requestedTop, H + radius + 2.0);
        if (Math.Abs(topZ - requestedTop) > 0.05)
            diags.Add($"Altura del asa ajustada a {topZ - H:0.#} mm para dejar espacio libre suficiente.");
        double zc = topZ - radius;
        double rc = Math.Min(Math.Max(radius * 1.5, 2.0), (zc - zEmbed) * 0.45);
        rc = Math.Min(rc, span * 0.22);
        rc = Math.Max(rc, 0.5);

        var path2d = new List<(double T, double Z)>();
        path2d.Add((tMin, zEmbed));
        // Left leg rising to the start of the left arc.
        const int arcSegs = 10;
        for (int i = 0; i <= arcSegs; i++)
        {
            double a = Math.PI - (Math.PI * 0.5) * i / arcSegs; // 180° -> 90°
            path2d.Add((tMin + rc + rc * Math.Cos(a), zc - rc + rc * Math.Sin(a)));
        }
        for (int i = 0; i <= arcSegs; i++)
        {
            double a = Math.PI * 0.5 - (Math.PI * 0.5) * i / arcSegs; // 90° -> 0°
            path2d.Add((tMax - rc + rc * Math.Cos(a), zc - rc + rc * Math.Sin(a)));
        }
        path2d.Add((tMax, zEmbed));

        var path3 = new List<V3>(path2d.Count);
        foreach (var (tt, zz) in path2d) path3.Add(new V3(center.X + dir.X * tt, center.Y + dir.Y * tt, zz));
        var tube = MeshBuilder.SweepTube(path3, radius, 16, RegionKind.Handle);
        if (tube.Triangles.Count == 0) return tube;
        built = true;
        return tube;
    }

    // ------------------------------------------------------------------ clipper helpers
    public static PathsD BuildClipperRegion(IReadOnlyList<Loop2> loops)
    {
        var paths = new PathsD();
        // Outers first (CCW).
        for (int i = 0; i < loops.Count; i++)
        {
            if (loops[i].IsHole || loops[i].Points.Count < 3) continue;
            var p = new PathD();
            foreach (var v in loops[i].Points) p.Add(new PointD(v.X, v.Y));
            if (PolygonOps.SignedArea(loops[i].Points) < 0) p.Reverse();
            paths.Add(p);
        }
        // Holes as CW paths so NonZero/offsetting treat them as cut-outs.
        for (int i = 0; i < loops.Count; i++)
        {
            if (!loops[i].IsHole || loops[i].Points.Count < 3) continue;
            var p = new PathD();
            foreach (var v in loops[i].Points) p.Add(new PointD(v.X, v.Y));
            if (PolygonOps.SignedArea(loops[i].Points) > 0) p.Reverse();
            paths.Add(p);
        }
        return paths;
    }

    public static List<PolyWithHoles> ClipperToPolygons(PathsD paths)
    {
        var outers = new List<(PathD Path, double Area)>();
        var holes = new List<PathD>();
        foreach (var p in paths)
        {
            if (p.Count < 3) continue;
            double a = Math.Abs(Clipper.Area(p));
            if (a < 1e-4) continue;
            if (Clipper.IsPositive(p)) outers.Add((p, a));
            else holes.Add(p);
        }
        var polys = outers.OrderByDescending(o => o.Area).Select(o => new PolyWithHoles
        {
            Outer = o.Path.Select(pt => new V2(pt.x, pt.y)).ToList()
        }).ToList();
        var outerAreas = outers.OrderByDescending(o => o.Area).Select(o => o.Area).ToList();
        foreach (var h in holes)
        {
            var test = new V2(h[0].x, h[0].y);
            int best = -1;
            for (int i = 0; i < polys.Count; i++)
            {
                if (outerAreas[i] <= Math.Abs(Clipper.Area(h))) continue;
                if (PolygonOps.PointInPolygon(test, polys[i].Outer)) { best = i; break; } // sorted by area descending => first is smallest containing
            }
            // The loop above scans largest first; find the smallest containing outer explicitly.
            if (best >= 0)
            {
                double bestArea = double.MaxValue; best = -1;
                for (int i = 0; i < polys.Count; i++)
                {
                    if (outerAreas[i] >= bestArea) continue;
                    if (PolygonOps.PointInPolygon(test, polys[i].Outer)) { best = i; bestArea = outerAreas[i]; }
                }
            }
            if (best >= 0) polys[best].Holes.Add(h.Select(pt => new V2(pt.x, pt.y)).ToList());
            else polys.Add(new PolyWithHoles { Outer = h.Select(pt => new V2(pt.x, pt.y)).ToList() });
        }
        return polys;
    }

    // ------------------------------------------------------------------ validation
    public static MeshValidation ValidateMesh(MeshData mesh)
    {
        var v = new MeshValidation();
        var edges = new Dictionary<long, int>();
        int degenerate = 0;
        double volume6 = 0;
        foreach (var t in mesh.Triangles)
        {
            var a = mesh.Vertices[t.A]; var b = mesh.Vertices[t.B]; var c = mesh.Vertices[t.C];
            var cross = V3.Cross(b - a, c - a);
            if (cross.Length * 0.5 < 1e-9) { degenerate++; continue; }
            volume6 += V3.Dot(a, V3.Cross(b, c));
            foreach (var (u, w) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                long key = u < w ? ((long)u << 32) | (uint)w : ((long)w << 32) | (uint)u;
                edges[key] = edges.TryGetValue(key, out int c0) ? c0 + 1 : 1;
            }
        }
        v.OpenEdges = edges.Values.Count(c => c == 1);
        v.NonManifoldEdges = edges.Values.Count(c => c > 2);
        v.DegenerateTriangles = degenerate;
        v.VolumeCm3 = volume6 / 6000.0; // mm^3 -> cm^3
        v.IsValid = v.OpenEdges == 0 && v.NonManifoldEdges == 0 && v.DegenerateTriangles == 0 && v.VolumeCm3 > 0.0005 && mesh.Triangles.Count > 0;
        if (v.OpenEdges > 0) v.Errors.Add($"{v.OpenEdges} aristas abiertas");
        if (v.NonManifoldEdges > 0) v.Errors.Add($"{v.NonManifoldEdges} aristas no manufold");
        if (v.DegenerateTriangles > 0) v.Errors.Add($"{v.DegenerateTriangles} triángulos degenerados");
        if (v.VolumeCm3 <= 0.0005) v.Errors.Add("Volumen nulo o negativo");
        return v;
    }
}

