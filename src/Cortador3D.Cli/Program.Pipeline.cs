using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Cli;

internal static partial class Program
{
    // ------------------------------------------------------------------ commands: inspect / generate
    private static async Task<int> RunPipelineAsync(ParsedArgs a, bool inspectOnly)
    {
        bool json = a.HasFlag("json");
        var sw = Stopwatch.StartNew();
        var cfg = LoadConfigAndApplyPreset(a, out string? projectSource, out string? projectSourceType);

        string? aiPrompt = a.Get("ai");
        string? svgInput = a.Get("svg");
        string? input = a.Get("input");
        if (input is null && a.Positionals.Count > 0) input = a.Positionals[0];
        if (a.Positionals.Count > 1) throw new CliUsageException("Solo se permite un archivo de entrada posicional.");
        if (string.IsNullOrWhiteSpace(input)) input = projectSource;
        if (string.IsNullOrWhiteSpace(input) && (inspectOnly || (string.IsNullOrWhiteSpace(aiPrompt) && string.IsNullOrWhiteSpace(svgInput))))
            throw new CliUsageException(inspectOnly
                ? "Falta la fuente: usa --input <imagen|modelo> o un archivo posicional."
                : "Falta una imagen/modelo o un prompt. Usa --input <archivo>, --ai \"descripción\" o --svg <archivo>.");
        string? fullInput = null;
        bool isImage = false, isModel = false;
        if (!string.IsNullOrWhiteSpace(input))
        {
            fullInput = Path.GetFullPath(input);
            if (!File.Exists(fullInput)) throw new CliRuntimeException($"No se encontró el archivo de entrada: {fullInput}");
            string ext = Path.GetExtension(fullInput).ToLowerInvariant();
            isImage = ImageExtensions.Contains(ext);
            isModel = ModelShapeExtractor.SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase);
            if (!isImage && !isModel)
                throw new CliUsageException($"Formato de entrada no soportado «{ext}». Imágenes: {string.Join(", ", ImageExtensions)}. Modelos: {string.Join(", ", ModelShapeExtractor.SupportedExtensions)}.");
        }

        // Output/format resolution first so usage errors happen before heavy work.
        string? fullOutput = null;
        string format = "stl";
        string? name = a.Get("name");
        if (!inspectOnly)
        {
            string? output = a.Get("output");
            string? formatOpt = a.Get("format")?.Trim().ToLowerInvariant();
            if (formatOpt is not null && formatOpt is not ("stl" or "3mf" or "obj"))
                throw new CliUsageException("Formato no válido. Usa stl, 3mf u obj.");
            if (output is not null)
            {
                fullOutput = Path.GetFullPath(output);
                string outExt = Path.GetExtension(fullOutput).TrimStart('.').ToLowerInvariant();
                if (formatOpt is not null) format = formatOpt;
                else if (outExt is "stl" or "3mf" or "obj") format = outExt;
                else throw new CliUsageException($"No se reconoce el formato por la extensión «{Path.GetExtension(fullOutput)}». Usa .stl, .3mf, .obj o --format.");
                if (string.IsNullOrEmpty(Path.GetExtension(fullOutput))) fullOutput += "." + format;
            }
            else
            {
                format = formatOpt ?? "stl";
                string baseName = !string.IsNullOrWhiteSpace(fullInput)
                    ? Path.GetFileNameWithoutExtension(fullInput) + "_cortador"
                    : !string.IsNullOrWhiteSpace(svgInput)
                        ? Path.GetFileNameWithoutExtension(svgInput) + "_cortador"
                        : "cortador";
                string outputDir = !string.IsNullOrWhiteSpace(fullInput)
                    ? Path.GetDirectoryName(fullInput) ?? Directory.GetCurrentDirectory()
                    : Directory.GetCurrentDirectory();
                fullOutput = Path.Combine(outputDir, baseName + "." + format);
            }
        }

        // Explicit overrides are applied before AI design so the agent sees the final target parameters.
        ApplySetOverrides(cfg, a);
        cfg.ClampToUiRanges();

        string? svg = null;
        string? svgSourcePath = null;
        string? aiText = null;
        string? aiModelUsed = null;
        double timeoutSec = AiCutterGeometry.DefaultTimeoutSeconds;
        if (a.Get("ai.timeout") is string timeoutText && !double.TryParse(timeoutText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out timeoutSec))
            throw new CliUsageException("--ai-timeout debe ser un número de segundos.");
        if (!string.IsNullOrWhiteSpace(svgInput))
        {
            string fullSvg = Path.GetFullPath(svgInput);
            if (!File.Exists(fullSvg)) throw new CliRuntimeException($"No se encontró el SVG: {fullSvg}");
            string baseSvg = File.ReadAllText(fullSvg);
            if (!string.IsNullOrWhiteSpace(aiPrompt))
            {
                var aiSettings = BuildGeometryAiSettings(a);
                try
                {
                    var aiResult = await AiCutterGeometry.GenerateSvgAsync(
                        fullInput, cfg, aiPrompt, aiSettings, a.Get("ai.model"), null, CancellationToken.None,
                        timeoutSec, currentSvg: baseSvg);
                    svg = aiResult.Svg;
                    aiText = aiResult.AgentText;
                    aiModelUsed = aiResult.Model;
                }
                catch (ShapeExtractionException ex) { throw new CliRuntimeException(ex.Message, ex); }
            }
            else
            {
                svg = baseSvg;
                svgSourcePath = fullSvg;
            }
        }
        else if (!string.IsNullOrWhiteSpace(fullInput) || !string.IsNullOrWhiteSpace(aiPrompt))
        {
            var aiSettings = BuildGeometryAiSettings(a);
            try
            {
                var aiResult = await AiCutterGeometry.GenerateSvgAsync(
                    fullInput, cfg, aiPrompt, aiSettings, a.Get("ai.model"), null, CancellationToken.None, timeoutSec);
                svg = aiResult.Svg;
                aiText = aiResult.AgentText;
                aiModelUsed = aiResult.Model;
            }
            catch (ShapeExtractionException ex) { throw new CliRuntimeException(ex.Message, ex); }
        }

        ShapeData shape;
        BuildResult result;
        try
        {
            string sourceDesc = !string.IsNullOrWhiteSpace(fullInput)
                ? Path.GetFileName(fullInput) + " · geometría IA (SVG)"
                : !string.IsNullOrWhiteSpace(svgSourcePath)
                    ? Path.GetFileName(svgSourcePath) + " · geometría SVG"
                    : "Diseño por prompt · geometría IA (SVG)";
            shape = AiSvgShapeExtractor.Extract(svg!, cfg, sourceDesc, aiText ?? "");
            if (svgSourcePath is null && aiText is not null && shape.DetailLines.Count == 0 &&
                cfg.StampEnabled && cfg.DetailMode != DetailMode.None)
            {
                // Retry once with an explicit correction when the model omitted interior details.
                try
                {
                    var retrySettings = BuildGeometryAiSettings(a);
                    var retry = await AiCutterGeometry.GenerateSvgAsync(fullInput, cfg,
                        AiCutterGeometry.StampDetailRetryPrompt,
                        retrySettings, a.Get("ai.model"), null, CancellationToken.None, timeoutSec, currentSvg: svg);
                    var retryShape = AiSvgShapeExtractor.Extract(retry.Svg, cfg, sourceDesc, retry.AgentText);
                    if (retryShape.DetailLines.Count > 0)
                    {
                        svg = retry.Svg;
                        aiText = retry.AgentText;
                        aiModelUsed = retry.Model;
                        shape = retryShape;
                    }
                }
                catch (Exception ex)
                {
                    shape.Diagnostics.Add("Se conservó la geometría original; no se pudo completar el reintento de detalles del sello: " + ex.Message);
                }
            }
            result = CutterBuilder.Build(shape, cfg);
        }
        catch (ShapeExtractionException ex) { throw new CliRuntimeException(ex.Message, ex); }
        catch (CutterBuildException ex) { throw new CliRuntimeException(ex.Message, ex); }

        string? svgOut = a.Get("svg-out");
        if (!string.IsNullOrWhiteSpace(svgOut))
        {
            string fullSvgOut = Path.GetFullPath(svgOut);
            string? dir = Path.GetDirectoryName(fullSvgOut);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(fullSvgOut, svg!, new UTF8Encoding(false));
            svgOut = fullSvgOut;
        }

        bool allowInvalid = a.HasFlag("allow-invalid");
        if (!result.Validation.IsValid && !allowInvalid && !inspectOnly)
        {
            string errors = string.Join("; ", result.Validation.Errors);
            throw new CliRuntimeException($"La malla no es válida ({errors}). Ajusta los parámetros o usa --allow-invalid para exportarla igualmente.");
        }

        bool flipped = false;
        long outputBytes = 0;
        string? projectOut = a.Get("project-out");
        if (!inspectOnly && fullOutput is not null)
        {
            flipped = Exporters.ShouldFlipStampForExport(cfg, result.Mesh);
            var exportMesh = flipped ? Exporters.ForUpsideDownPrint(result.Mesh) : result.Mesh;
            try
            {
                string? dir = Path.GetDirectoryName(fullOutput);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                Exporters.Export(fullOutput, format, exportMesh, name);
                outputBytes = new FileInfo(fullOutput).Length;
            }
            catch (Exception ex) { throw new CliRuntimeException($"No se pudo exportar el archivo: {ex.Message}", ex); }
        }
        if (!string.IsNullOrWhiteSpace(projectOut))
        {
            try
            {
                string fullProject = Path.GetFullPath(projectOut);
                string? dir = Path.GetDirectoryName(fullProject);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                ProjectStore.Save(fullProject, new ProjectFile
                {
                    SourceType = fullInput is null ? "prompt" : isImage ? "image" : "model",
                    SourcePath = fullInput ?? "",
                    GeometrySvg = svg ?? "",
                    GeometrySummary = aiText ?? "",
                    Config = cfg.Clone()
                });
                projectOut = fullProject;
            }
            catch (Exception ex) { throw new CliRuntimeException($"No se pudo guardar el proyecto: {ex.Message}", ex); }
        }

        var s = result.Stats;
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["command"] = inspectOnly ? "inspect" : "generate",
            ["input"] = fullInput,
            ["sourceType"] = fullInput is null ? "prompt" : isImage ? "image" : "model",
            ["geometrySource"] = svgSourcePath is not null ? "svg-file" : "ai-opencode-svg",
            ["svgInput"] = svgSourcePath,
            ["svgOut"] = svgOut,
            ["ai"] = aiText is null ? null : new Dictionary<string, object?>
            {
                ["used"] = true,
                ["provider"] = "opencode",
                ["model"] = aiModelUsed,
                ["text"] = aiText
            },
            ["config"] = cfg.ToContextDictionary(),
            ["shape"] = new Dictionary<string, object?>
            {
                ["widthMm"] = Round(shape.WidthMm),
                ["heightMm"] = Round(shape.HeightMm),
                ["loopCount"] = shape.Loops.Count(l => !l.IsHole),
                ["holeCount"] = shape.Loops.Count(l => l.IsHole),
                ["totalVertices"] = shape.Loops.Sum(l => l.Points.Count),
                ["detailLines"] = shape.DetailLines.Count,
                ["loops"] = shape.Loops.Select(l => new Dictionary<string, object?>
                {
                    ["isHole"] = l.IsHole,
                    ["vertices"] = l.Points.Count,
                    ["areaMm2"] = Round(Math.Abs(l.Area), 2)
                }).ToList(),
                ["sourceDescription"] = shape.SourceDescription,
                ["diagnostics"] = shape.Diagnostics
            },
            ["mesh"] = new Dictionary<string, object?>
            {
                ["triangles"] = s.TriangleCount,
                ["widthMm"] = Round(s.WidthMm),
                ["depthMm"] = Round(s.DepthMm),
                ["heightMm"] = Round(s.HeightMm),
                ["bodyHeightMm"] = Round(s.BodyHeightMm),
                ["volumeCm3"] = Round(s.VolumeCm3, 3),
                ["weightGrams"] = Round(s.ApproxWeightGrams, 2),
                ["contourCount"] = s.ContourCount,
                ["holeCount"] = s.HoleCount,
                ["detailLineCount"] = s.DetailLineCount,
                ["watertight"] = s.Watertight,
                ["validation"] = new Dictionary<string, object?>
                {
                    ["isValid"] = result.Validation.IsValid,
                    ["openEdges"] = result.Validation.OpenEdges,
                    ["nonManifoldEdges"] = result.Validation.NonManifoldEdges,
                    ["degenerateTriangles"] = result.Validation.DegenerateTriangles,
                    ["errors"] = result.Validation.Errors
                }
            },
            ["diagnostics"] = result.Diagnostics,
            ["elapsedMs"] = sw.ElapsedMilliseconds
        };
        if (!string.IsNullOrWhiteSpace(projectOut)) payload["projectFile"] = projectOut;
        if (!inspectOnly && fullOutput is not null)
        {
            payload["output"] = fullOutput;
            payload["format"] = format;
            payload["sizeBytes"] = outputBytes;
            payload["flippedForPrint"] = flipped;
        }

        if (json)
        {
            PrintJson(payload);
        }
        else if (!a.HasFlag("quiet"))
        {
            if (inspectOnly)
            {
                Console.WriteLine($"OK  {Path.GetFileName(fullInput ?? "")}: {shape.Loops.Count} contorno(s), {shape.Loops.Sum(l => l.Points.Count)} vértice(s), {shape.DetailLines.Count} trazo(s) de relieve");
            }
            else
            {
                Console.WriteLine($"OK  {fullOutput} ({format.ToUpperInvariant()}, {Math.Max(1, outputBytes / 1024)} KB{(flipped ? ", boca abajo para imprimir" : "")})");
            }
            Console.WriteLine($"    malla: {s.TriangleCount:N0} triángulos, {s.WidthMm:0.#}×{s.DepthMm:0.#}×{s.HeightMm:0.#} mm, {s.VolumeCm3:0.##} cm³, {(result.Validation.IsValid ? "estanca" : "REVISAR")}");
            if (shape.Diagnostics.Count > 0) Console.WriteLine("    forma: " + string.Join(" | ", shape.Diagnostics));
            if (result.Diagnostics.Count > 0) Console.WriteLine("    avisos: " + string.Join(" | ", result.Diagnostics));
            if (!string.IsNullOrWhiteSpace(aiText)) Console.WriteLine("    IA: " + aiText.ReplaceLineEndings(" "));
            if (!string.IsNullOrWhiteSpace(projectOut)) Console.WriteLine($"    proyecto: {projectOut}");
        }
        return 0;
    }

}
