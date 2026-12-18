using System.Diagnostics;
using System.IO;
using System.Text;

namespace Cortador3D.Services;

/// <summary>
/// Short-lived private OpenCode server process. Reads the listening URL and password printed on
/// stdout, exposes a cancellable ready wait and guarantees the process tree can be stopped.
/// </summary>
internal sealed class OpenCodeServer : IDisposable
{
    private readonly Process _process;
    private readonly TaskCompletionSource<string> _urlTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string> _passwordTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringBuilder _stderr = new();
    private readonly object _stderrLock = new();
    private bool _disposed;

    public string? BaseUrl { get; private set; }
    public string? Password { get; private set; }
    public Process Process => _process;

    public string ErrorText
    {
        get
        {
            lock (_stderrLock) return _stderr.ToString().Trim();
        }
    }

    private OpenCodeServer(Process process)
    {
        _process = process;
    }

    public static OpenCodeServer? TryStart(string cli, int port)
    {
        var psi = new ProcessStartInfo
        {
            FileName = cli,
            Arguments = $"serve --hostname 127.0.0.1 --port {port} --print-logs",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var server = new OpenCodeServer(process);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            string line = e.Data;
            int li = line.IndexOf("server listening on", StringComparison.OrdinalIgnoreCase);
            if (li >= 0)
            {
                string url = line[(li + "server listening on".Length)..].Trim();
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    server._urlTcs.TrySetResult(url.TrimEnd('/'));
            }
            int pi = line.IndexOf("server password", StringComparison.OrdinalIgnoreCase);
            if (pi >= 0)
                server._passwordTcs.TrySetResult(line[(pi + "server password".Length)..].Trim());
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (server._stderrLock)
            {
                if (server._stderr.Length < 2000) server._stderr.AppendLine(e.Data);
            }
        };
        try
        {
            if (!process.Start()) { process.Dispose(); return null; }
        }
        catch
        {
            process.Dispose();
            return null;
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return server;
    }

    /// <summary>Waits until both URL and password were announced, the process exits or the token cancels.</summary>
    public async Task<bool> WaitForReadyAsync(CancellationToken ct)
    {
        try
        {
            await Task.WhenAny(
                Task.WhenAll(_urlTcs.Task, _passwordTcs.Task),
                Task.Delay(Timeout.Infinite, ct),
                Task.Run(() =>
                {
                    try { _process.WaitForExit(); } catch { }
                }));
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        if (!_urlTcs.Task.IsCompleted || !_passwordTcs.Task.IsCompleted) return false;
        BaseUrl = await _urlTcs.Task;
        Password = await _passwordTcs.Task;
        return true;
    }

    public async Task StopAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await Task.WhenAny(_process.WaitForExitAsync(), Task.Delay(1500));
            }
        }
        catch { /* already gone */ }
        finally { try { _process.Dispose(); } catch { } }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
        try { _process.Dispose(); } catch { }
    }
}
