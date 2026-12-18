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

internal static partial class Program
{
    private const string Version = "1.1.0";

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

}
