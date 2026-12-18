using System.IO;
using System.Text;
using System.Text.Json;

namespace Cortador3D.Services;

public sealed class AiSettings
{
    public string Provider { get; set; } = "opencode";
    public string OpenCodeCliPath { get; set; } = "";
    public string OpenCodeGeometryModel { get; set; } = AiService.DefaultGeometryModel;
    public string OpenAiBaseUrl { get; set; } = "https://api.openai.com/v1";
    public string OpenAiModel { get; set; } = "gpt-4o-mini";
    public string OpenAiApiKey { get; set; } = "";

    public AiSettings Clone() => new()
    {
        Provider = Provider, OpenCodeCliPath = OpenCodeCliPath, OpenCodeGeometryModel = OpenCodeGeometryModel,
        OpenAiBaseUrl = OpenAiBaseUrl,
        OpenAiModel = OpenAiModel, OpenAiApiKey = OpenAiApiKey
    };
}

public sealed class AiOpenCodeModel
{
    public string ProviderId { get; set; } = "";
    public string ModelId { get; set; } = "";
    public string Name { get; set; } = "";
    public string Key => $"{ProviderId}/{ModelId}";
    public bool SupportsVision { get; set; }
    public List<string> Variants { get; set; } = new();
    public bool IsRecommended { get; set; }
}

public static class AiSettingsStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static AiSettings Load()
    {
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
            {
                var settings = JsonSerializer.Deserialize<AiSettings>(File.ReadAllText(AppPaths.SettingsFile), Options) ?? new AiSettings();
                // Migrate the old slow default (which could stall for minutes) to the recommended fast model.
                if (string.IsNullOrWhiteSpace(settings.OpenCodeGeometryModel) ||
                    string.Equals(settings.OpenCodeGeometryModel.Trim(), "opencode/deepseek-v4.1-flash", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(settings.OpenCodeGeometryModel.Trim(), "opencode/deepseek-v4.1-flash-fast", StringComparison.OrdinalIgnoreCase))
                {
                    settings.OpenCodeGeometryModel = AiService.DefaultGeometryModel;
                }
                return settings;
            }
        }
        catch { /* corrupt settings fall back to defaults */ }
        return new AiSettings();
    }

    public static void Save(AiSettings settings)
    {
        try { File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, Options), new UTF8Encoding(false)); }
        catch { /* settings persistence must never crash the app */ }
    }
}

public sealed class AiReply
{
    public string Text { get; set; } = "";
    public Dictionary<string, object?>? Patch { get; set; }
    public string? Error { get; set; }
    public bool Ok => string.IsNullOrEmpty(Error);
}
