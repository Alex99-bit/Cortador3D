using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Cli;

internal sealed class CliUsageException(string message) : Exception(message);
internal sealed class CliRuntimeException(string message, Exception? inner = null) : Exception(message, inner);

internal sealed class ParsedArgs
{
    public string? Command { get; set; }
    public List<string> Positionals { get; } = new();
    public Dictionary<string, List<string>> Options { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Add(string key, string value)
    {
        if (!Options.TryGetValue(key, out var list)) { list = new List<string>(); Options[key] = list; }
        list.Add(value);
    }

    public string? Get(string key) =>
        Options.TryGetValue(key, out var list) && list.Count > 0 ? list[^1] : null;

    public IReadOnlyList<string> GetAll(string key) =>
        Options.TryGetValue(key, out var list) ? list : Array.Empty<string>();

    public bool HasFlag(string flag) => Flags.Contains(flag);
}

internal sealed class AiOutcome
{
    public string Text { get; set; } = "";
    public Dictionary<string, object?>? Patch { get; set; }
    public List<string> Applied { get; set; } = new();
}

internal static class Program
{
    private const string Version = "1.0.0";

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly JsonSerializerOptions ConfigJson = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };

    private static readonly Dictionary<string, (double Min, double Max, double Step)> Ranges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TargetWidthMm"] = (30, 160, 1),
        ["SmoothingLevel"] = (0, 4, 1),
        ["SimplifyToleranceMm"] = (0.01, 0.2, 0.005),
        ["ContourMaxVertices"] = (16, 2000, 4),
        ["MinIslandAreaMm2"] = (0, 150, 1),
        ["Threshold"] = (0, 255, 1),
        ["CleanupRadiusPx"] = (0, 4, 1),
        ["ModelResolution"] = (128, 1024, 32),
        ["ModelRotationDeg"] = (0, 180, 5),
        ["CutHeightMm"] = (8, 45, 0.5),
        ["WallThicknessMm"] = (0.8, 4, 0.1),
        ["EdgeBevelWidthMm"] = (0, 1.5, 0.05),
        ["EdgeBevelHeightMm"] = (0.2, 5, 0.1),
        ["FlangeWidthMm"] = (0.5, 8, 0.25),
        ["FlangeThicknessMm"] = (0.8, 6, 0.1),
        ["StampRecessMm"] = (1, 15, 0.5),
        ["StampPlateThicknessMm"] = (0.8, 4, 0.1),
        ["DetailThreshold"] = (0, 255, 5),
        ["DetailHeightMm"] = (0.4, 3, 0.1),
        ["DetailWidthMm"] = (0.8, 4, 0.1),
        ["DetailMarginMm"] = (0, 6, 0.1),
        ["DetailSimplifyMm"] = (0.05, 0.5, 0.01),
        ["HandleHeightMm"] = (5, 35, 1),
        ["HandleDiameterMm"] = (3, 12, 0.5),
        ["HandleAngleDeg"] = (0, 180, 5),
        ["HandleFootLiftMm"] = (0.3, 3, 0.1)
    };

    private static readonly Dictionary<string, string> ValueOptionNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--input"] = "input", ["-i"] = "input",
        ["--output"] = "output", ["-o"] = "output",
        ["--format"] = "format", ["-f"] = "format",
        ["--config"] = "config", ["-c"] = "config", ["--project"] = "config",
        ["--set"] = "set", ["-s"] = "set",
        ["--preset"] = "preset", ["-p"] = "preset",
        ["--ai"] = "ai", ["--prompt"] = "ai", ["--ai-prompt"] = "ai",
        ["--svg"] = "svg", ["--geometry-svg"] = "svg",
        ["--svg-out"] = "svg-out",
        ["--ai-provider"] = "ai.provider",
        ["--ai-model"] = "ai.model",
        ["--ai-base-url"] = "ai.base-url",
        ["--ai-key"] = "ai.key",
        ["--ai-cli"] = "ai.cli",
        ["--ai-timeout"] = "ai.timeout", ["--timeout"] = "ai.timeout",
        ["--project-out"] = "project-out",
        ["--name"] = "name"
    };

    private static readonly Dictionary<string, string> FlagNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["--json"] = "json",
        ["--help"] = "help", ["-h"] = "help",
        ["--version"] = "version", ["-V"] = "version",
        ["--allow-invalid"] = "allow-invalid",
        ["--vision-only"] = "vision-only",
        ["--quiet"] = "quiet"
    };

    [STAThread]
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        bool jsonRequested = args.Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase));
        string? commandGuess = args.FirstOrDefault(a => !a.StartsWith("-"));
        ParsedArgs? parsed = null;
        try
        {
            parsed = Parse(args);
            bool json = parsed.HasFlag("json");
            string? command = parsed.Command;

            if (parsed.HasFlag("version") && command is null)
            {
                WriteVersion(json);
                return 0;
            }
            if (string.IsNullOrEmpty(command) || command == "help" || parsed.HasFlag("help"))
            {
                PrintHelp(command);
                return 0;
            }
            command = NormalizeCommand(command);
            switch (command)
            {
                case "generate":
                    return await RunPipelineAsync(parsed, inspectOnly: false);
                case "inspect":
                    return await RunPipelineAsync(parsed, inspectOnly: true);
                case "options":
                    return RunOptions(parsed);
                case "presets":
                    return RunPresets(parsed);
                case "ai":
                    return await RunAiCommandAsync(parsed);
                case "ai-models":
                case "models":
                    return await RunAiModelsAsync(parsed);
                case "version":
                    WriteVersion(json);
                    return 0;
                default:
                    throw new CliUsageException($"Comando desconocido: «{parsed.Command}». Usa «help» para ver los comandos disponibles.");
            }
        }
        catch (CliUsageException ex)
        {
            WriteError(parsed?.Command ?? commandGuess, ex.Message, "usage", parsed?.HasFlag("json") ?? jsonRequested);
            return 2;
        }
        catch (CliRuntimeException ex)
        {
            WriteError(parsed?.Command ?? commandGuess, ex.Message, "runtime", parsed?.HasFlag("json") ?? jsonRequested);
            return 1;
        }
        catch (Exception ex)
        {
            WriteError(parsed?.Command ?? commandGuess, ex.Message, ex.GetType().Name, parsed?.HasFlag("json") ?? jsonRequested);
            return 1;
        }
    }

    // ------------------------------------------------------------------ argument parsing
    private static ParsedArgs Parse(string[] args)
    {
        var p = new ParsedArgs();
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg == "--")
            {
                for (int j = i + 1; j < args.Length; j++)
                {
                    if (p.Command is null) p.Command = args[j];
                    else p.Positionals.Add(args[j]);
                }
                break;
            }
            if (arg.StartsWith("-", StringComparison.Ordinal) && arg.Length > 1)
            {
                string name = arg;
                string? inline = null;
                int eq = arg.IndexOf('=');
                if (eq > 0)
                {
                    name = arg[..eq];
                    inline = arg[(eq + 1)..];
                }
                if (FlagNames.TryGetValue(name, out string? flag))
                {
                    if (inline is not null) throw new CliUsageException($"La opción {name} no acepta valor.");
                    p.Flags.Add(flag);
                    continue;
                }
                if (ValueOptionNames.TryGetValue(name, out string? key))
                {
                    string value;
                    if (inline is not null) value = inline;
                    else
                    {
                        if (i + 1 >= args.Length) throw new CliUsageException($"Falta el valor para {name}.");
                        value = args[++i];
                    }
                    p.Add(key, value);
                    continue;
                }
                throw new CliUsageException($"Opción desconocida: {name}");
            }
            if (p.Command is null) p.Command = arg.ToLowerInvariant();
            else p.Positionals.Add(arg);
        }
        return p;
    }

    private static string NormalizeCommand(string command) => command.Trim().ToLowerInvariant() switch
    {
        "build" or "make" or "export" => "generate",
        "analyze" or "info" or "check" => "inspect",
        "params" or "schema" => "options",
        "preset" => "presets",
        "assistant" => "ai",
        _ => command.Trim().ToLowerInvariant()
    };

    // ------------------------------------------------------------------ commands: options / presets / version
    private static int RunOptions(ParsedArgs a)
    {
        bool json = a.HasFlag("json");
        var options = new List<Dictionary<string, object?>>();
        var enums = new Dictionary<string, object?>();
        var defaults = new CutterConfig();
        foreach (var prop in typeof(CutterConfig).GetProperties()
                     .Where(p => p.CanWrite && p.Name != "AppliedFromAi")
                     .OrderBy(p => p.MetadataToken))
        {
            var item = new Dictionary<string, object?>
            {
                ["name"] = prop.Name,
                ["type"] = prop.PropertyType.IsEnum ? "enum" : prop.PropertyType == typeof(bool) ? "bool" : prop.PropertyType == typeof(double) ? "number" : prop.PropertyType.Name,
                ["default"] = prop.PropertyType.IsEnum ? prop.GetValue(defaults)?.ToString() : prop.GetValue(defaults)
            };
            if (Ranges.TryGetValue(prop.Name, out var range))
            {
                item["min"] = range.Min;
                item["max"] = range.Max;
                item["step"] = range.Step;
            }
            if (prop.PropertyType.IsEnum && prop.PropertyType.IsEnum)
            {
                var values = new List<Dictionary<string, string>>();
                foreach (var name in Enum.GetNames(prop.PropertyType))
                {
                    string display = name;
                    var attr = prop.PropertyType.GetField(name)?.GetCustomAttribute<DisplayNameAttribute>();
                    if (attr is not null) display = attr.Name;
                    values.Add(new Dictionary<string, string> { ["value"] = name, ["display"] = display });
                }
                item["values"] = values;
                enums[prop.PropertyType.Name] = values;
            }
            options.Add(item);
        }

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["command"] = "options",
            ["options"] = options,
            ["enums"] = enums,
            ["presets"] = CutterPresets.All.Select(p => new Dictionary<string, object?>
            {
                ["tag"] = p.Tag, ["title"] = p.Title, ["description"] = p.Description
            }).ToList(),
            ["formats"] = new[] { "stl", "3mf", "obj" },
            ["aiDefaultModel"] = AiService.DefaultGeometryModel,
            ["sourceExtensions"] = new Dictionary<string, string[]>
            {
                ["image"] = ImageExtensions,
                ["model"] = ModelShapeExtractor.SupportedExtensions
            }
        };
        if (json)
        {
            PrintJson(payload);
            return 0;
        }
        Console.WriteLine("Parámetros de CutterConfig (nombre, tipo, valor por defecto, rango/valores):");
        foreach (var item in options)
        {
            string name = (string)item["name"]!;
            string type = (string)item["type"]!;
            string extra = item.TryGetValue("min", out var min)
                ? $"{min}..{item["max"]} (paso {item["step"]})"
                : item.TryGetValue("values", out var valsObj) && valsObj is List<Dictionary<string, string>> vals
                    ? string.Join(" | ", vals.Select(v => v["value"]))
                    : "";
            Console.WriteLine($"  {name} ({type}) = {item["default"]}  {extra}");
        }
        Console.WriteLine();
        Console.WriteLine("Plantillas: " + string.Join(", ", CutterPresets.All.Select(p => p.Tag)));
        return 0;
    }

    private static int RunPresets(ParsedArgs a)
    {
        bool json = a.HasFlag("json");
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["command"] = "presets",
            ["presets"] = CutterPresets.All.Select(p => new Dictionary<string, object?>
            {
                ["tag"] = p.Tag, ["title"] = p.Title, ["description"] = p.Description
            }).ToList()
        };
        if (json) { PrintJson(payload); return 0; }
        foreach (var p in CutterPresets.All)
            Console.WriteLine($"{p.Tag,-8} {p.Title,-12} {p.Description}");
        return 0;
    }

    private static void WriteVersion(bool json)
    {
        if (json) PrintJson(new Dictionary<string, object?> { ["ok"] = true, ["name"] = "cortador3d-cli", ["version"] = Version });
        else Console.WriteLine($"cortador3d-cli {Version}");
    }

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
                        "REVISIÓN: faltan detalles interiores claramente distinguibles en la fuente. Añade solo los rasgos que realmente se vean; no inventes ni completes partes ambiguas. Manténlos dentro de la silueta y fuera de los huecos.",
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
            flipped = cfg.StampEnabled && cfg.StampExportUpsideDown && cfg.HandleType == HandleType.None &&
                      result.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail);
            var exportMesh = flipped ? Exporters.ForUpsideDownPrint(result.Mesh) : result.Mesh;
            try
            {
                string? dir = Path.GetDirectoryName(fullOutput);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                switch (format)
                {
                    case "stl": Exporters.ExportStl(fullOutput, exportMesh); break;
                    case "3mf": Exporters.Export3Mf(fullOutput, exportMesh, name ?? Path.GetFileNameWithoutExtension(fullOutput)); break;
                    default: Exporters.ExportObj(fullOutput, exportMesh); break;
                }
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

    // ------------------------------------------------------------------ commands: ai
    private static async Task<int> RunAiCommandAsync(ParsedArgs a)
    {
        bool json = a.HasFlag("json");
        string? prompt = a.Get("ai");
        if (string.IsNullOrWhiteSpace(prompt) && a.Positionals.Count > 0)
            prompt = string.Join(" ", a.Positionals);
        if (string.IsNullOrWhiteSpace(prompt))
            throw new CliUsageException("Falta la instrucción para la IA. Usa --ai \"texto\" o pásala como texto posicional.");

        var cfg = LoadConfigAndApplyPreset(a, out string? projectSource, out _);
        string? input = a.Get("input") ?? projectSource;
        string? fullInput = null;
        if (!string.IsNullOrWhiteSpace(input))
        {
            fullInput = Path.GetFullPath(input);
            if (!File.Exists(fullInput)) throw new CliRuntimeException($"No se encontró el archivo de entrada: {fullInput}");
        }
        var aiOutcome = await ApplyAiAsync(cfg, prompt, a, fullInput);
        ApplySetOverrides(cfg, a);
        cfg.ClampToUiRanges();

        string? projectOut = a.Get("project-out");
        if (!string.IsNullOrWhiteSpace(projectOut))
        {
            string fullProject = Path.GetFullPath(projectOut);
            string? dir = Path.GetDirectoryName(fullProject);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            ProjectStore.Save(fullProject, new ProjectFile
            {
                SourceType = fullInput is null ? "none" : (ImageExtensions.Contains(Path.GetExtension(fullInput).ToLowerInvariant()) ? "image" : "model"),
                SourcePath = fullInput ?? "",
                Config = cfg.Clone()
            });
            projectOut = fullProject;
        }

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["command"] = "ai",
            ["input"] = fullInput,
            ["reply"] = new Dictionary<string, object?>
            {
                ["text"] = aiOutcome.Text,
                ["patch"] = aiOutcome.Patch,
                ["applied"] = aiOutcome.Applied
            },
            ["config"] = cfg.ToContextDictionary(),
            ["projectFile"] = projectOut
        };
        if (json)
        {
            PrintJson(payload);
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(aiOutcome.Text)) Console.WriteLine(aiOutcome.Text);
            if (aiOutcome.Applied.Count > 0) Console.WriteLine("Cambios aplicados: " + string.Join(", ", aiOutcome.Applied));
            if (aiOutcome.Patch is null || aiOutcome.Patch.Count == 0) Console.WriteLine("(Sin cambios de parámetros propuestos)");
            if (!string.IsNullOrWhiteSpace(projectOut)) Console.WriteLine("Proyecto guardado: " + projectOut);
        }
        return 0;
    }

    // ------------------------------------------------------------------ commands: ai-models
    private static async Task<int> RunAiModelsAsync(ParsedArgs a)
    {
        bool json = a.HasFlag("json");
        var settings = AiSettingsStore.Load();
        if (a.Get("ai.cli") is string cliPath && !string.IsNullOrWhiteSpace(cliPath)) settings.OpenCodeCliPath = cliPath;
        if (a.Get("ai.provider") is string provider && !string.IsNullOrWhiteSpace(provider))
        {
            string p = provider.Trim().ToLowerInvariant();
            if (p is not ("opencode" or "local"))
                throw new CliUsageException("El catálogo de modelos solo está disponible con --ai-provider opencode.");
        }
        List<AiOpenCodeModel> models;
        try
        {
            models = await AiService.ListOpenCodeModelsAsync(settings, visionOnly: a.HasFlag("vision-only"));
        }
        catch (Exception ex)
        {
            throw new CliRuntimeException("No se pudo consultar el catálogo de modelos de OpenCode: " + ex.Message, ex);
        }
        string defaultModel = AiService.DefaultGeometryModel;
        string defaultBase = defaultModel.Split('#')[0];
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["command"] = "ai-models",
            ["provider"] = "opencode",
            ["defaultModel"] = defaultModel,
            ["recommendedLabel"] = AiService.RecommendedGeometryModelLabel,
            ["visionOnly"] = a.HasFlag("vision-only"),
            ["count"] = models.Count,
            ["models"] = models.Select(m => new Dictionary<string, object?>
            {
                ["key"] = m.Key,
                ["name"] = m.Name,
                ["provider"] = m.ProviderId,
                ["id"] = m.ModelId,
                ["vision"] = m.SupportsVision,
                ["variants"] = m.Variants,
                ["recommended"] = string.Equals(m.Key, defaultBase, StringComparison.OrdinalIgnoreCase)
            }).ToList()
        };
        if (json)
        {
            PrintJson(payload);
            return 0;
        }
        Console.WriteLine($"Modelo recomendado: {defaultModel}");
        foreach (var m in models)
        {
            string star = string.Equals(m.Key, defaultBase, StringComparison.OrdinalIgnoreCase) ? " ★" : "";
            string vision = m.SupportsVision ? "visión" : "solo texto";
            string variants = m.Variants.Count > 0 ? " · variantes: " + string.Join("/", m.Variants.Take(6)) : "";
            Console.WriteLine($"  {m.Key,-48} {m.Name} ({vision}){variants}{star}");
        }
        return 0;
    }

    // ------------------------------------------------------------------ config helpers
    private static CutterConfig LoadConfigAndApplyPreset(ParsedArgs a, out string? projectSource, out string? projectSourceType)
    {
        projectSource = null;
        projectSourceType = null;
        var cfg = new CutterConfig();
        string? configPath = a.Get("config");
        if (!string.IsNullOrWhiteSpace(configPath))
        {
            string fullConfig = Path.GetFullPath(configPath);
            if (!File.Exists(fullConfig)) throw new CliRuntimeException($"No se encontró el archivo de configuración: {fullConfig}");
            try
            {
                string text = File.ReadAllText(fullConfig);
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                    throw new CliUsageException("El archivo de configuración debe contener un objeto JSON.");
                bool isProject = doc.RootElement.EnumerateObject().Any(p => string.Equals(p.Name, "Config", StringComparison.OrdinalIgnoreCase));
                if (isProject)
                {
                    var project = ProjectStore.Load(fullConfig);
                    cfg = project.Config ?? new CutterConfig();
                    projectSource = project.SourcePath;
                    projectSourceType = project.SourceType;
                    if (!string.IsNullOrWhiteSpace(projectSource) && !Path.IsPathRooted(projectSource))
                    {
                        string? baseDir = Path.GetDirectoryName(fullConfig);
                        if (!string.IsNullOrEmpty(baseDir))
                        {
                            string candidate = Path.GetFullPath(Path.Combine(baseDir, projectSource));
                            if (File.Exists(candidate)) projectSource = candidate;
                        }
                    }
                }
                else
                {
                    var patch = new Dictionary<string, object?>();
                    foreach (var prop in doc.RootElement.EnumerateObject())
                        patch[prop.Name] = prop.Value.Clone();
                    var applied = cfg.ApplyPartial(patch);
                    if (applied.Count != patch.Count)
                    {
                        var unknown = patch.Keys.Where(k => !applied.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
                        if (unknown.Count > 0)
                            throw new CliUsageException("Claves desconocidas o inválidas en la configuración: " + string.Join(", ", unknown));
                    }
                }
            }
            catch (CliUsageException) { throw; }
            catch (JsonException ex) { throw new CliUsageException("JSON de configuración no válido: " + ex.Message); }
            catch (Exception ex) { throw new CliRuntimeException($"No se pudo leer la configuración: {ex.Message}", ex); }
        }

        string? preset = a.Get("preset");
        if (!string.IsNullOrWhiteSpace(preset))
        {
            if (!CutterPresets.Apply(cfg, preset))
                throw new CliUsageException($"Plantilla desconocida «{preset}». Disponibles: {string.Join(", ", CutterPresets.All.Select(p => p.Tag))}.");
        }
        return cfg;
    }

    private static void ApplySetOverrides(CutterConfig cfg, ParsedArgs a)
    {
        foreach (string item in a.GetAll("set"))
        {
            int eq = item.IndexOf('=');
            if (eq <= 0) throw new CliUsageException($"Formato inválido para --set: «{item}». Usa --set Parametro=valor.");
            string key = item[..eq].Trim();
            string value = item[(eq + 1)..].Trim();
            var applied = cfg.ApplyPartial(new Dictionary<string, object?> { [key] = value });
            if (applied.Count == 0)
                throw new CliUsageException($"Parámetro desconocido o valor inválido: {key}={value}. Ejecuta «cortador3d-cli options --json» para ver parámetros y valores permitidos.");
        }
    }

    // ------------------------------------------------------------------ AI helper
    private static AiSettings BuildGeometryAiSettings(ParsedArgs a)
    {
        var settings = AiSettingsStore.Load();
        string? provider = a.Get("ai.provider")?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(provider))
        {
            settings.Provider = provider switch
            {
                "opencode" or "local" => "opencode",
                _ => throw new CliUsageException("La generación de geometría con IA usa OpenCode local con herramientas. Usa --ai-provider opencode.")
            };
        }
        if (a.Get("ai.cli") is string cli && !string.IsNullOrWhiteSpace(cli)) settings.OpenCodeCliPath = cli;
        if (a.Get("ai.key") is string key && !string.IsNullOrWhiteSpace(key)) settings.OpenAiApiKey = key;
        if (a.Get("ai.base-url") is string baseUrl && !string.IsNullOrWhiteSpace(baseUrl)) settings.OpenAiBaseUrl = baseUrl;
        return settings;
    }

    private static async Task<AiOutcome> ApplyAiAsync(CutterConfig cfg, string prompt, ParsedArgs a, string? inputPath)
    {
        var settings = AiSettingsStore.Load();
        string? provider = a.Get("ai.provider")?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(provider))
        {
            settings.Provider = provider switch
            {
                "openai" or "openai-compatible" or "api" => "openai",
                "opencode" or "local" => "opencode",
                _ => throw new CliUsageException("Proveedor IA no válido. Usa opencode u openai.")
            };
        }
        if (a.Get("ai.model") is string model && !string.IsNullOrWhiteSpace(model)) settings.OpenAiModel = model;
        if (a.Get("ai.base-url") is string baseUrl && !string.IsNullOrWhiteSpace(baseUrl)) settings.OpenAiBaseUrl = baseUrl;
        if (a.Get("ai.key") is string key && !string.IsNullOrWhiteSpace(key)) settings.OpenAiApiKey = key;
        if (a.Get("ai.cli") is string cli && !string.IsNullOrWhiteSpace(cli)) settings.OpenCodeCliPath = cli;

        double timeoutSec = AiCutterGeometry.DefaultTimeoutSeconds;
        if (a.Get("ai.timeout") is string ts && !double.TryParse(ts, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out timeoutSec))
            throw new CliUsageException("--ai-timeout debe ser un número de segundos.");
        if (timeoutSec < 5) timeoutSec = 5;

        using var service = new AiService(settings);
        try { await service.InitializeAsync(); }
        catch (Exception ex) { throw new CliRuntimeException("No se pudo iniciar el asistente: " + ex.Message, ex); }
        if (!service.IsConnected)
        {
            throw new CliRuntimeException(
                $"No se pudo conectar con el asistente ({service.StatusText}): {service.DetailText}. " +
                "Configura Ajustes IA en la app o pasa --ai-provider openai --ai-base-url <url> --ai-model <modelo> --ai-key <clave> (o --ai-cli <ruta> para OpenCode local).");
        }

        string context = BuildAiContext(cfg, inputPath);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSec));
        AiReply reply;
        try { reply = await service.SendAsync(prompt, context, null, cts.Token); }
        catch (Exception ex) { throw new CliRuntimeException("Error al consultar la IA: " + ex.Message, ex); }
        if (!reply.Ok) throw new CliRuntimeException("La IA devolvió un error: " + reply.Error);

        var outcome = new AiOutcome
        {
            Text = reply.Text,
            Patch = reply.Patch
        };
        if (reply.Patch is { Count: > 0 })
        {
            outcome.Applied = cfg.ApplyPartial(reply.Patch);
            cfg.ClampToUiRanges();
        }
        return outcome;
    }

    private static string BuildAiContext(CutterConfig cfg, string? inputPath)
    {
        var sb = new StringBuilder();
        if (string.IsNullOrWhiteSpace(inputPath))
        {
            sb.AppendLine("No hay fuente cargada todavía.");
        }
        else
        {
            string ext = Path.GetExtension(inputPath).ToLowerInvariant();
            string kind = ImageExtensions.Contains(ext) ? "imagen" : "modelo 3D";
            sb.AppendLine($"Fuente: {kind} «{Path.GetFileName(inputPath)}» (se generará localmente después de aplicar los parámetros).");
        }
        try
        {
            var json = JsonSerializer.Serialize(cfg.ToContextDictionary(), new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            sb.AppendLine("Parámetros actuales del cortador (JSON): " + json);
        }
        catch { }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ output helpers
    private static double Round(double value, int digits = 3) => Math.Round(value, digits);

    private static void PrintJson(object value) => Console.WriteLine(JsonSerializer.Serialize(value, JsonOut));

    private static void WriteError(string? command, string message, string code, bool json)
    {
        if (json)
        {
            PrintJson(new Dictionary<string, object?>
            {
                ["ok"] = false,
                ["command"] = command,
                ["error"] = message,
                ["errorType"] = code
            });
        }
        else
        {
            Console.Error.WriteLine("ERROR: " + message);
        }
    }

    private static void PrintHelp(string? command)
    {
        string cmd = (command ?? "").Trim().ToLowerInvariant();
        if (cmd is "generate" or "build" or "make" or "export")
        {
            Console.WriteLine("""
Uso: cortador3d-cli generate [--input <archivo> | --ai "<descripción>"] --output <archivo> [opciones]

Genera un cortador desde una imagen/modelo, desde una descripción de texto o a
partir de un SVG existente. La IA de OpenCode crea o modifica la geometría SVG;
la aplicación la convierte localmente a STL/3MF/OBJ.

Opciones principales:
  -i, --input <archivo>      Imagen/modelo opcional en generate; también posicional.
  -o, --output <archivo>     Archivo de salida; por defecto se usa <entrada>_cortador o cortador.<formato>.
  -f, --format <stl|3mf|obj> Formato de salida (si falta se deduce de la extensión; por defecto stl).
  -c, --config <archivo>     Proyecto .cortador3d o JSON plano con parámetros de CutterConfig.
  -p, --preset <nombre>      classic | stamp | handle | mini | bare.
  -s, --set <Parametro=valor> Sobrescribe cualquier parámetro (repetible; se aplica antes de la IA).
      --ai "<instrucción>"   Crea desde texto, refina la fuente o modifica el SVG indicado.
      --svg <archivo>        Convierte un SVG; si se combina con --ai, lo modifica con ese prompt.
      --svg-out <archivo>    Guarda el SVG que ha generado la IA.
      --project-out <archivo> Guarda también el proyecto .cortador3d usado.
      --name <título>        Título para el archivo 3MF.
      --allow-invalid        Exporta aunque la malla no pase la validación de estanqueidad.
      --json                 Salida JSON para agentes/scripts.

IA de geometría (OpenCode local con herramientas):
      --ai-provider opencode  --ai-model <proveedor/modelo[#variante]>  --ai-cli <ruta>
      --ai-timeout <segundos>   (120 por defecto; aborta si no hay respuesta en 60 s)
      Modelo recomendado por defecto: opencode-go/gpt-5.6-luna#low
      Lista los modelos disponibles con: cortador3d-cli ai-models --vision-only --json

Ejemplos:
  cortador3d-cli generate -i samples/estrella.png -p stamp -o out/estrella.stl --json
  cortador3d-cli generate -i samples/galleta.png --set TargetWidthMm=95 --ai "Simplifica la silueta" -o out/galleta.3mf --json
  cortador3d-cli generate --ai "Un gato sentado con ojos sencillos para el sello" -p stamp -o out/gato.stl --json
  cortador3d-cli generate --svg out/gato.svg --ai "Añade bigotes y acorta la cola" -o out/gato_v2.stl --json
  cortador3d-cli generate -i samples/estrella.png --svg out/estrella.svg -o out/estrella.stl --json
""");
            return;
        }
        if (cmd == "inspect")
        {
            Console.WriteLine("""
Uso: cortador3d-cli inspect --input <archivo> [opciones]

La IA diseña la geometría SVG a partir de la fuente, la app la convierte, construye
la malla y devuelve estadísticas y diagnósticos sin escribir archivos. Acepta las
mismas opciones de configuración que generate (--config, --preset, --set, --ai,
--svg, --json), sin --output/--format.
""");
            return;
        }
        if (cmd == "ai")
        {
            Console.WriteLine("""
Uso: cortador3d-cli ai "<instrucción>" [opciones]

Pide al asistente IA un parche de parámetros (sin generar malla) y devuelve el
texto, el parche propuesto y la configuración resultante. Acepta --config,
--preset, --set, --input (para contexto), --project-out y las opciones --ai-*.

Ejemplo:
  cortador3d-cli ai "Activa el sello y añade un asa puente" --json
""");
            return;
        }
        if (cmd is "ai-models" or "models")
        {
            Console.WriteLine($"""
Uso: cortador3d-cli ai-models [--vision-only] [--ai-cli <ruta>] [--json]

Lista los modelos de chat que ofrece la instalación local de OpenCode, con sus
variantes y si admiten imágenes. El modelo recomendado para diseñar cortadores
es {AiService.DefaultGeometryModel}; puedes usarlo con --ai-model <clave>.

Ejemplo:
  cortador3d-cli ai-models --vision-only --json
""");
            return;
        }
        Console.WriteLine($"""
Cortador3D Studio CLI {Version} — diseño de geometría con IA y generación local de cortadores

Uso:
  cortador3d-cli <comando> [opciones]

Comandos:
  generate (build, make)   Genera y exporta un cortador (STL/3MF/OBJ).
  inspect  (analyze)       Analiza la fuente y devuelve forma, malla y diagnósticos sin exportar.
  ai                       Pide a la IA un parche de parámetros en lenguaje natural.
  ai-models (models)       Lista los modelos ofrecidos por OpenCode (con visión y variantes).
  options  (params)        Lista parámetros, tipos, valores por defecto y rangos en JSON.
  presets  (preset)        Lista plantillas rápidas disponibles.
  version                  Muestra la versión.

Opciones globales:
  --json                   Salida JSON estructurada (recomendada para agentes).
  -h, --help               Muestra esta ayuda o la de un comando.
  -V, --version            Muestra la versión.

Flujo típico para un agente:
  1. cortador3d-cli options --json                       (descubrir parámetros)
  2. cortador3d-cli inspect -i imagen.png --json         (comprobar forma/malla)
  3. cortador3d-cli generate -i imagen.png -o salida.stl --set TargetWidthMm=80 --json
  4. Desde texto: cortador3d-cli generate --ai "una estrella con sello" -p stamp -o salida.stl --json
  5. Modificar SVG: cortador3d-cli generate --svg base.svg --ai "añade una sonrisa" -o nuevo.stl --json

La geometría 2D la diseña la IA conectada (OpenCode local) en SVG; la app convierte
ese SVG a malla 3D y exporta el resultado. «inspect» sigue necesitando una fuente.
""");
    }
}
