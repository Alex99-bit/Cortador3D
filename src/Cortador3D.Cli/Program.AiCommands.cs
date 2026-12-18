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

}
