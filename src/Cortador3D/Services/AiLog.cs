using System.IO;

namespace Cortador3D.Services;

/// <summary>Opt-in diagnostic log for AI calls (enabled with the CORTADOR3D_AI_LOG environment variable).</summary>
internal static class AiLog
{
    public static void Write(string message)
    {
        string? path = Environment.GetEnvironmentVariable("CORTADOR3D_AI_LOG");
        if (string.IsNullOrEmpty(path)) return;
        try { File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}"); } catch { }
    }
}
