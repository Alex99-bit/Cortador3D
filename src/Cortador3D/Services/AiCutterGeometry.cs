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
    public string Model { get; set; } = "";
}

/// <summary>
/// AI-first geometry generation: runs the locally connected OpenCode model to create or edit the
/// cutter's 2D SVG, optionally attaching a source image/model and/or including the current SVG as
/// an editable base. The application parses that SVG and converts it into the final 3D cutter.
/// </summary>
public static partial class AiCutterGeometry
{
    public const double DefaultTimeoutSeconds = 120;
    private const double IdleTimeoutSeconds = 60;

    /// <summary>Follow-up instruction used once when a stamp design came back without interior detail lines.</summary>
    public const string StampDetailRetryPrompt =
        "REVISIÓN: faltan detalles interiores claramente distinguibles en la fuente. Añade solo los rasgos que realmente se vean; no inventes ni completes partes ambiguas. Manténlos dentro de la silueta y fuera de los huecos.";

    private sealed class ModelUnavailableException(string message) : Exception(message);
    private sealed class NoSvgException(string message) : Exception(message);
    private sealed class AttemptTimeoutException(string message, bool canceled) : Exception(message)
    {
        public bool Canceled { get; } = canceled;
    }

    public static async Task<AiGeometryResult> GenerateSvgAsync(
        string? sourcePath,
        CutterConfig config,
        string? extraInstruction = null,
        AiSettings? settingsOverride = null,
        string? modelOverride = null,
        Action<string>? onProgress = null,
        CancellationToken ct = default,
        double timeoutSeconds = DefaultTimeoutSeconds,
        bool allowRetry = true,
        string? currentSvg = null)
    {
        bool hasSource = !string.IsNullOrWhiteSpace(sourcePath);
        if (hasSource && !File.Exists(sourcePath))
            throw new ShapeExtractionException($"No se encontró el archivo fuente: {sourcePath}");
        if (!hasSource && string.IsNullOrWhiteSpace(extraInstruction) && string.IsNullOrWhiteSpace(currentSvg))
            throw new ShapeExtractionException("Para crear un cortador sin imagen, escribe una descripción en el prompt.");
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

        string tempRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Temp", "opencode", "Cortador3D");
        string workDir = Path.Combine(tempRoot, "ai-geom-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDir);
        string? attachedPath = null;
        string safeName = "";
        if (hasSource)
        {
            string ext = Path.GetExtension(sourcePath ?? "");
            if (string.IsNullOrEmpty(ext)) ext = ".bin";
            safeName = "source" + ext.ToLowerInvariant();
            attachedPath = Path.Combine(workDir, safeName);
            File.Copy(sourcePath!, attachedPath, overwrite: true);
        }
        // Project-local OpenCode config: deny every tool and force a single response so the model
        // answers directly with the SVG instead of wandering through agent tools/MCPs.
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
            string prompt = BuildPrompt(safeName, sourcePath, config, extraInstruction, currentSvg);
            string preferredModel = ResolvePreferredModel(modelOverride, settings);
            var candidates = BuildModelCandidates(preferredModel, explicitOverride: !string.IsNullOrWhiteSpace(modelOverride));
            var unavailable = new List<string>();
            for (int i = 0; i < candidates.Count; i++)
            {
                string model = candidates[i];
                try
                {
                    return await GenerateWithModelAsync(cli, workDir, attachedPath, prompt, model,
                        onProgress, ct, timeoutSeconds, allowRetry);
                }
                catch (ModelUnavailableException ex)
                {
                    AiLog.Write($"MODEL UNAVAILABLE model={model}: {ex.Message}");
                    unavailable.Add($"{model}: {ex.Message}");
                    if (i + 1 < candidates.Count)
                    {
                        AiLog.Write($"FALLBACK next={candidates[i + 1]}");
                        try { onProgress?.Invoke($"Modelo {model} no disponible; probando {candidates[i + 1]}…"); } catch { }
                    }
                }
            }
            throw new ShapeExtractionException(
                "Ningún modelo de OpenCode está disponible para diseñar la geometría. " +
                (unavailable.Count > 0 ? string.Join(" | ", unavailable.TakeLast(3)) : "") +
                " Revisa Ajustes de IA o elige otro modelo en el catálogo de OpenCode.");
        }
        finally
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CORTADOR3D_KEEP_AI_TMP")))
            {
                try { Directory.Delete(workDir, recursive: true); } catch { }
            }
        }
    }

    private static string ResolvePreferredModel(string? modelOverride, AiSettings settings)
    {
        string? explicitModel = string.IsNullOrWhiteSpace(modelOverride) ? null : modelOverride.Trim();
        if (!string.IsNullOrWhiteSpace(explicitModel)) return explicitModel;
        string? configured = string.IsNullOrWhiteSpace(settings.OpenCodeGeometryModel) ? null : settings.OpenCodeGeometryModel.Trim();
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        string? envModel = Environment.GetEnvironmentVariable("CORTADOR3D_AI_MODEL")?.Trim();
        if (!string.IsNullOrWhiteSpace(envModel)) return envModel;
        return AiService.DefaultGeometryModel;
    }

    private static List<string> BuildModelCandidates(string preferredModel, bool explicitOverride)
    {
        var list = new List<string> { preferredModel };
        if (!explicitOverride)
        {
            // If the preferred model uses a variant (provider/model#low), fall back to the base model too.
            int hash = preferredModel.IndexOf('#');
            if (hash > 0) AddCandidate(list, preferredModel[..hash]);
            foreach (string fallback in AiService.GeometryModelFallbacks) AddCandidate(list, fallback);
        }
        return list;
    }

    private static void AddCandidate(List<string> list, string candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate)) return;
        if (!list.Contains(candidate, StringComparer.OrdinalIgnoreCase)) list.Add(candidate);
    }

    private static async Task<AiGeometryResult> GenerateWithModelAsync(
        string cli,
        string workDir,
        string? attachedPath,
        string prompt,
        string model,
        Action<string>? onProgress,
        CancellationToken ct,
        double timeoutSeconds,
        bool allowRetry)
    {
        int maxAttempts = allowRetry ? 2 : 1;
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                return await RunAttemptAsync(cli, workDir, attachedPath, prompt, model, onProgress, ct, timeoutSeconds);
            }
            catch (NoSvgException) when (attempt + 1 < maxAttempts && !ct.IsCancellationRequested)
            {
                AiLog.Write($"No SVG en la respuesta; reintentando una vez. model={model}");
            }
            catch (NoSvgException ex)
            {
                throw new ShapeExtractionException(ex.Message);
            }
            catch (AttemptTimeoutException ex)
            {
                throw new ShapeExtractionException(ex.Message);
            }
        }
        throw new ShapeExtractionException("La IA no devolvió un SVG utilizable.");
    }

    private static async Task<AiGeometryResult> RunAttemptAsync(
        string cli,
        string workDir,
        string? attachedPath,
        string prompt,
        string model,
        Action<string>? onProgress,
        CancellationToken ct,
        double timeoutSeconds)
    {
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
        psi.ArgumentList.Add("--model");
        psi.ArgumentList.Add(model);
        if (!string.IsNullOrWhiteSpace(attachedPath))
        {
            psi.ArgumentList.Add("--file");
            psi.ArgumentList.Add(attachedPath);
        }
        psi.ArgumentList.Add(prompt);

        AiLog.Write($"START cli={cli} args={psi.ArgumentList.Count} model={model} promptChars={prompt.Length}");
        var agentText = new StringBuilder();
        var stderr = new StringBuilder();
        string? jsonError = null;

        using var overallCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        overallCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, timeoutSeconds)));
        using var idleCts = CancellationTokenSource.CreateLinkedTokenSource(overallCts.Token);
        idleCts.CancelAfter(TimeSpan.FromSeconds(IdleTimeoutSeconds));
        void Touch()
        {
            try { if (!idleCts.IsCancellationRequested) idleCts.CancelAfter(TimeSpan.FromSeconds(IdleTimeoutSeconds)); } catch { }
        }

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        if (!proc.Start())
            throw new ShapeExtractionException("No se pudo iniciar el agente de OpenCode.");

        async Task ReadStdoutAsync()
        {
            string? line;
            while ((line = await proc.StandardOutput.ReadLineAsync()) is not null)
            {
                Touch();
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
                            AiLog.Write("TEXT " + text[..Math.Min(300, text.Length)].ReplaceLineEndings(" "));
                            try { onProgress?.Invoke(text); } catch { }
                        }
                    }
                    else if (type == "tool_use")
                    {
                        string tool = root.TryGetProperty("part", out var p2) &&
                                      p2.TryGetProperty("tool", out var toolEl) ? toolEl.GetString() ?? "" : "";
                        AiLog.Write("TOOL " + tool);
                        try { onProgress?.Invoke("Herramienta IA: " + tool); } catch { }
                    }
                    else if (type == "error")
                    {
                        jsonError = root.TryGetProperty("error", out var err)
                            ? err.ToString()
                            : line;
                        AiLog.Write("ERROR " + jsonError[..Math.Min(300, jsonError.Length)]);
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
                Touch();
                if (stderr.Length < 8000) stderr.AppendLine(line);
                AiLog.Write("STDERR " + line[..Math.Min(300, line.Length)]);
            }
        }

        var outTask = ReadStdoutAsync();
        var errTask = ReadStderrAsync();
        try
        {
            await proc.WaitForExitAsync(idleCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            await Task.WhenAny(Task.WhenAll(outTask, errTask), Task.Delay(800));
            bool canceled = ct.IsCancellationRequested;
            bool totalTimeout = overallCts.IsCancellationRequested;
            if (canceled)
                throw new AttemptTimeoutException("Generación con IA cancelada.", true);
            if (totalTimeout)
                throw new AttemptTimeoutException(
                    $"La IA tardó más de {timeoutSeconds:0} s en diseñar la geometría. Aumenta el tiempo o simplifica la instrucción.", false);
            throw new AttemptTimeoutException(
                $"La IA dejó de responder durante más de {IdleTimeoutSeconds:0} s con el modelo {model}. Prueba otro modelo en Ajustes de IA.", false);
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
            if (!string.IsNullOrWhiteSpace(jsonError) && IsModelUnavailable(jsonError))
                throw new ModelUnavailableException(jsonError);
            string detail = fullText.Trim();
            if (detail.Length > 500) detail = detail[^500..];
            string errText = stderr.ToString().Trim();
            if (errText.Length > 300) errText = errText[^300..];
            if (!string.IsNullOrWhiteSpace(jsonError))
                errText = string.IsNullOrEmpty(errText) ? jsonError : jsonError + " " + errText;
            if (errText.Length > 400) errText = errText[..400];
            throw new NoSvgException(
                "La IA no devolvió un SVG utilizable." +
                (string.IsNullOrEmpty(detail) ? "" : " Respuesta: " + detail) +
                (string.IsNullOrEmpty(errText) ? "" : " Error: " + errText) +
                (proc.ExitCode != 0 ? $" (código {proc.ExitCode})" : ""));
        }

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
            SvgPath = svgPath,
            Model = model
        };
    }

    private static bool IsModelUnavailable(string error)
    {
        return error.Contains("no-route", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Model unavailable", StringComparison.OrdinalIgnoreCase)
            || error.Contains("ModelNotFound", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Model not found", StringComparison.OrdinalIgnoreCase)
            || error.Contains("invalid-request", StringComparison.OrdinalIgnoreCase)
            || error.Contains("does not support", StringComparison.OrdinalIgnoreCase);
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

}
