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

}
