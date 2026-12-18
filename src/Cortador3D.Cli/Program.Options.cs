using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cortador3D.Models;
using Cortador3D.Services;

namespace Cortador3D.Cli;

internal static partial class Program
{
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
            if (CutterOptionRanges.TryGet(prop.Name, out var range))
            {
                item["min"] = range.Min;
                item["max"] = range.Max;
                item["step"] = range.Step;
            }
            if (prop.PropertyType.IsEnum)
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

}
