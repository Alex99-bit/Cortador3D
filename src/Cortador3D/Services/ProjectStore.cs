using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cortador3D.Models;

namespace Cortador3D.Services;

public sealed class ProjectFile
{
    public int Version { get; set; } = 3;
    /// <summary>"image", "model", "prompt" or "none".</summary>
    public string SourceType { get; set; } = "none";
    public string SourcePath { get; set; } = "";
    /// <summary>Cached editable AI geometry so prompt-created designs reopen without regeneration.</summary>
    public string GeometrySvg { get; set; } = "";
    public string GeometrySummary { get; set; } = "";
    public CutterConfig Config { get; set; } = new();
}

public static class ProjectStore
{
    public const string Extension = ".cortador3d";
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
        };
        o.Converters.Add(new JsonStringEnumConverter());
        return o;
    }

    public static void Save(string path, ProjectFile project)
    {
        File.WriteAllText(path, JsonSerializer.Serialize(project, Options), new System.Text.UTF8Encoding(false));
    }

    public static ProjectFile Load(string path)
    {
        var json = File.ReadAllText(path);
        var project = JsonSerializer.Deserialize<ProjectFile>(json, Options) ?? throw new InvalidDataException("El archivo de proyecto está vacío o no es válido.");
        project.Config ??= new CutterConfig();
        // Ensure all defaults exist when loading projects from older versions.
        var defaults = new CutterConfig();
        if (project.Config.TargetWidthMm <= 0) project.Config.TargetWidthMm = defaults.TargetWidthMm;
        // v1 projects stored the old coarse simplification tolerance (default 0.12 mm). Migrate to the
        // new adaptive contour default so old projects also benefit from smooth curves.
        if (project.Version < 2)
        {
            if (project.Config.SimplifyToleranceMm > 0.08) project.Config.SimplifyToleranceMm = defaults.SimplifyToleranceMm;
            project.Version = 2;
        }
        if (project.Version < 3) project.Version = 3;
        return project;
    }
}

public static class AppPaths
{
    public static string DataDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Cortador3D");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static string SettingsFile => Path.Combine(DataDir, "settings.json");
    public static string ExportsDir
    {
        get
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Cortador3D", "Exportaciones");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
