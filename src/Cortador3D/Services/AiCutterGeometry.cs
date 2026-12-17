using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class AiGeometryResult
{
    public string Svg { get; set; } = "";
    public string AgentText { get; set; } = "";
    public string SvgPath { get; set; } = "";
}

/// <summary>
/// AI-first geometry generation: runs the locally connected OpenCode vision model with the source
/// image attached and asks it to return the cutter's 2D geometry as an SVG. The application parses
/// that SVG and converts it into the final 3D cutter. No local image heuristics are used here.
/// </summary>
public static class AiCutterGeometry
{
    private static void Log(string message)
    {
        string? path = Environment.GetEnvironmentVariable("CORTADOR3D_AI_LOG");
        if (string.IsNullOrEmpty(path)) return;
        try { File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}"); } catch { }
    }

    public static async Task<AiGeometryResult> GenerateSvgAsync(
        string sourcePath,
        CutterConfig config,
        string? extraInstruction = null,
        AiSettings? settingsOverride = null,
        string? modelOverride = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default,
        double timeoutSeconds = 180,
        bool allowRetry = true)
    {
        if (!File.Exists(sourcePath))
            throw new ShapeExtractionException($"No se encontró el archivo fuente: {sourcePath}");
        var settings = settingsOverride ?? AiSettingsStore.Load();
        if (!string.Equals(settings.Provider, "opencode", StringComparison.OrdinalIgnoreCase))
        {
            throw new ShapeExtractionException(
                "La generación con IA usa OpenCode local con herramientas. Cambia el proveedor a «OpenCode local» en Ajustes IA " +
                "o ejecuta la CLI con --ai-provider opencode.");
        }
        string? cli = AiService.DiscoverOpenCodeCli(settings.OpenCodeCliPath);
        if (cli is null)
        {
            throw new ShapeExtractionException(
                "No se encontró opencode-cli.exe. Instala OpenCode o indica su ruta en Ajustes IA (o con --ai-cli).");
        }

        string workDir = Path.Combine(Path.GetTempPath(), "Cortador3D", "ai-geom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        string ext = Path.GetExtension(sourcePath);
        if (string.IsNullOrEmpty(ext)) ext = ".bin";
        string safeName = "source" + ext.ToLowerInvariant();
        string attachedPath = Path.Combine(workDir, safeName);
        File.Copy(sourcePath, attachedPath, overwrite: true);
        // Project-local OpenCode config: deny every tool and force a single text-only turn so the
        // vision model answers directly with the SVG instead of wandering through agent tools/MCPs.
        string configJson = """
            {
              "$schema": "https://opencode.ai/config.json",
              "permissions": [
                { "action": "*", "resource": "*", "effect": "deny" }
              ],
              "agents": {
                "build": { "steps": 1 }
              }
            }
            """;
        File.WriteAllText(Path.Combine(workDir, "opencode.json"), configJson, new UTF8Encoding(false));

        try
        {
            string prompt = BuildPrompt(safeName, sourcePath, config, extraInstruction);
            var psi = new ProcessStartInfo
            {
                FileName = cli,
                WorkingDirectory = workDir,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("run");
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("json");
            psi.ArgumentList.Add("--archived");
            psi.ArgumentList.Add("--title");
            psi.ArgumentList.Add("Cortador3D AI geometry");
            string model = (modelOverride ?? Environment.GetEnvironmentVariable("CORTADOR3D_AI_MODEL"))?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(model)) model = "opencode/deepseek-v4.1-flash";
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(model);
            psi.ArgumentList.Add("--file");
            psi.ArgumentList.Add(attachedPath);
            psi.ArgumentList.Add(prompt);

            Log($"START cli={cli} args={psi.ArgumentList.Count} model={modelOverride ?? ""} promptChars={prompt.Length}");
            var agentText = new StringBuilder();
            var stderr = new StringBuilder();
            string? jsonError = null;

            using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!proc.Start())
                throw new ShapeExtractionException("No se pudo iniciar el agente de OpenCode.");

            async Task ReadStdoutAsync()
            {
                string? line;
                while ((line = await proc.StandardOutput.ReadLineAsync()) is not null)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using var doc = JsonDocument.Parse(line);
                        var root = doc.RootElement;
                        string type = root.TryGetProperty("type", out var tp) ? tp.GetString() ?? "" : "";
                        if (type == "text" && root.TryGetProperty("part", out var part) &&
                            part.TryGetProperty("text", out var textEl))
                        {
                            string text = textEl.GetString() ?? "";
                            if (!string.IsNullOrWhiteSpace(text))
                            {
                                agentText.AppendLine(text);
                                Log("TEXT " + text[..Math.Min(300, text.Length)].ReplaceLineEndings(" "));
                                try { onProgress?.Invoke(text); } catch { }
                            }
                        }
                        else if (type == "tool_use")
                        {
                            string tool = root.TryGetProperty("part", out var p2) &&
                                          p2.TryGetProperty("tool", out var toolEl) ? toolEl.GetString() ?? "" : "";
                            Log("TOOL " + tool);
                            try { onProgress?.Invoke("Herramienta IA: " + tool); } catch { }
                        }
                        else if (type == "error")
                        {
                            jsonError = root.TryGetProperty("error", out var err)
                                ? err.ToString()
                                : line;
                            Log("ERROR " + jsonError[..Math.Min(300, jsonError.Length)]);
                        }
                    }
                    catch (JsonException)
                    {
                        // Ignore non-JSON log lines on stdout.
                    }
                }
            }

            async Task ReadStderrAsync()
            {
                string? line;
                while ((line = await proc.StandardError.ReadLineAsync()) is not null)
                {
                    if (stderr.Length < 8000) stderr.AppendLine(line);
                    Log("STDERR " + line[..Math.Min(300, line.Length)]);
                }
            }

            var outTask = ReadStdoutAsync();
            var errTask = ReadStderrAsync();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, timeoutSeconds)));
            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                throw new ShapeExtractionException(ct.IsCancellationRequested
                    ? "Generación con IA cancelada."
                    : $"La IA tardó más de {timeoutSeconds:0} s en diseñar la geometría. Aumenta el tiempo o simplifica la instrucción.");
            }
            await Task.WhenAll(outTask, errTask);

            string fullText = agentText.ToString();
            string? svg = ExtractSvgFromText(fullText);
            string svgPath = Path.Combine(workDir, "cutter.svg");
            if (!File.Exists(svgPath))
            {
                var candidates = Directory.GetFiles(workDir, "*.svg", SearchOption.TopDirectoryOnly);
                if (candidates.Length > 0)
                    svgPath = candidates.OrderByDescending(File.GetLastWriteTimeUtc).First();
            }
            if (File.Exists(svgPath))
            {
                string fileSvg = File.ReadAllText(svgPath, Encoding.UTF8);
                if (svg is null || fileSvg.Contains("<svg", StringComparison.OrdinalIgnoreCase)) svg = fileSvg;
            }
            if (svg is null)
            {
                if (allowRetry && !ct.IsCancellationRequested)
                {
                    Log("No SVG en la respuesta; reintentando una vez.");
                    return await GenerateSvgAsync(sourcePath, config, extraInstruction, settingsOverride, modelOverride,
                        onProgress, ct, timeoutSeconds, allowRetry: false);
                }
                string detail = fullText.Trim();
                if (detail.Length > 500) detail = detail[^500..];
                string errText = stderr.ToString().Trim();
                if (errText.Length > 300) errText = errText[^300..];
                throw new ShapeExtractionException(
                    "La IA no devolvió un SVG utilizable." +
                    (string.IsNullOrEmpty(detail) ? "" : " Respuesta: " + detail) +
                    (string.IsNullOrEmpty(errText) ? "" : " Error: " + errText) +
                    (proc.ExitCode != 0 ? $" (código {proc.ExitCode})" : ""));
            }
            if (proc.ExitCode != 0 && svg is null)
                throw new ShapeExtractionException("El agente de IA terminó con error: " + (jsonError ?? stderr.ToString().Trim()));

            string rawText = fullText.Trim();
            string summary = rawText.StartsWith("<svg", StringComparison.OrdinalIgnoreCase)
                ? $"SVG diseñado por la IA ({svg.Length:N0} caracteres)."
                : "SVG diseñado por la IA.";
            if (!rawText.StartsWith("<svg", StringComparison.OrdinalIgnoreCase))
            {
                int svgAt = rawText.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
                if (svgAt > 0)
                {
                    summary = rawText[..svgAt].Trim();
                    if (summary.Length > 300) summary = summary[..300] + "…";
                    if (summary.Length == 0) summary = "SVG diseñado por la IA.";
                }
            }
            return new AiGeometryResult
            {
                Svg = svg,
                AgentText = summary,
                SvgPath = svgPath
            };
        }
        finally
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CORTADOR3D_KEEP_AI_TMP")))
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }
    }

    private static string? ExtractSvgFromText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        int start = text.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        int end = text.LastIndexOf("</svg>", StringComparison.OrdinalIgnoreCase);
        if (end < start) return null;
        return text[start..(end + 6)];
    }

    private static string BuildPrompt(string attachedFileName, string sourcePath, CutterConfig cfg, string? extraInstruction)
    {
        string ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        string kind = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tif" or ".tiff" ? "imagen" : "modelo 3D";
        var sb = new StringBuilder();
        sb.AppendLine("Eres un diseñador experto de geometría 2D para cortadores de galletas imprimibles en 3D.");
        sb.AppendLine($"Tienes adjunta la fuente «{attachedFileName}» ({kind}). Mírala directamente con tu visión.");
        sb.AppendLine("NO uses herramientas, NO ejecutes shell, Python ni scripts, y NO navegues por la web. Responde de forma directa y rápida.");
        sb.AppendLine();
        sb.AppendLine("Responde ÚNICAMENTE con el código SVG completo, sin markdown, sin explicaciones y sin texto antes o después.");
        sb.AppendLine("CONTRATO OBLIGATORIO DEL SVG:");
        sb.AppendLine("- Un único elemento <svg xmlns=\"http://www.w3.org/2000/svg\" width=\"100mm\" height=\"100mm\" viewBox=\"0 0 100 100\"> ... </svg>.");
        sb.AppendLine("- Grupo <g id=\"silhouette\" fill=\"#000\" fill-rule=\"evenodd\"> ... </g>: silueta cerrada de la figura principal (el objeto que será el cortador).");
        sb.AppendLine("  * Usa <path> con curvas suaves C/Q o muchos puntos, <polygon>, <circle>, <ellipse> o <rect> cerrados.");
        sb.AppendLine("  * Representa los huecos (agujeros, letras O/A/D, donas) como subpaths cerrados dentro de silhouette.");
        sb.AppendLine("  * No incluyas el fondo ni ruido; limpia la silueta manteniendo las proporciones de la figura.");
        sb.AppendLine("- Grupo <g id=\"detail\" fill=\"none\" stroke=\"#000\" stroke-width=\"0.6\"> ... </g>: OBLIGATORIO siempre que la imagen tenga cualquier detalle interior visible (ojos, boca, cejas, pliegues, textos, dibujos, líneas interiores, contornos de zonas de color).");
        sb.AppendLine("  * Incluye TODOS los detalles interiores de la imagen como líneas centrales ABIERTAS (sin Z) con curvas suaves C/Q o líneas; no los resumas ni los omitas.");
        sb.AppendLine("  * Las líneas deben quedar dentro de la silueta y en la misma posición relativa que en la imagen original. Se usarán como relieve del sello.");
        sb.AppendLine("  * Incluye los detalles SIEMPRE, aunque StampEnabled sea false; la app los ignorará si el sello está apagado.");
        sb.AppendLine("  * Solo deja el grupo vacío si la figura no tiene absolutamente ningún detalle interior.");
        sb.AppendLine("- No uses <text> (convierte letras a paths), ni scripts, ni imágenes externas, ni filtros, ni transformaciones complejas.");
        sb.AppendLine("- La silueta debe ser fiel y con curvas suaves (C/Q o suficientes puntos); no devuelvas un polígono tosco de pocos lados.");
        sb.AppendLine($"- Parámetros del cortador: TargetWidthMm={cfg.TargetWidthMm:0.##}; StampEnabled={(cfg.StampEnabled ? "true" : "false")}; DetailMode={cfg.DetailMode}.");
        if (!string.IsNullOrWhiteSpace(extraInstruction))
        {
            sb.AppendLine();
            sb.AppendLine("INSTRUCCIÓN ADICIONAL DEL USUARIO:");
            sb.AppendLine(extraInstruction.Trim());
        }
        sb.AppendLine();
        sb.AppendLine("Empieza ahora tu respuesta directamente con <svg y termina con </svg>.");
        return sb.ToString();
    }
}
