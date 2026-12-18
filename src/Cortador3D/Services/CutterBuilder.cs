using Clipper2Lib;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class CutterBuildException(string message) : Exception(message);

/// <summary>Builds the complete printable cookie cutter mesh from 2D contours and the full option set.</summary>
public static partial class CutterBuilder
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
}
