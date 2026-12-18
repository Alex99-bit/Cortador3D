using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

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

/// <summary>
/// Connects the app to the assistant. Preferred mode starts a private OpenCode server from the locally
/// installed OpenCode CLI (the same service that powers the user's OpenCode app); a generic
/// OpenAI-compatible HTTP endpoint is available as a fallback.
/// </summary>
public sealed class AiService : IDisposable
{
    /// <summary>
    /// Default model for designing cutter geometry. GPT-5.6 Luna with the "low" reasoning variant
    /// produced accurate silhouettes/details in ~10 s in local benchmarks (much faster and more
    /// reliable than the old opencode/deepseek-v4.1-flash default, which could stall for minutes).
    /// </summary>
    public const string DefaultGeometryModel = "opencode-go/gpt-5.6-luna#low";
    public const string RecommendedGeometryModelLabel = "GPT-5.6 Luna";

    /// <summary>Fallback chain used when the configured/default model is not routed by OpenCode.</summary>
    public static readonly string[] GeometryModelFallbacks =
    {
        "opencode-go/gpt-5.6-luna#low",
        "opencode/gpt-5.6-luna#low",
        "opencode-go/gpt-5.6-luna",
        "opencode/claude-haiku-4-5",
        "opencode-go/deepseek-v4.1-flash#low",
        "opencode/deepseek-v4.1-flash#low"
    };

    public const string SystemPrompt = """
Eres el asistente experto integrado en Cortador3D Studio, una aplicación de escritorio para diseñar cortadores de galletas imprimibles en 3D a partir de una imagen o un modelo 3D.
Responde siempre en español, de forma clara, práctica y breve (máximo 8 frases salvo que el usuario pida más detalle). Eres un asistente de conversación: no tienes herramientas disponibles, no explores archivos ni carpetas y no intentes modificar nada por tu cuenta.
Conoces el contexto actual del proyecto que se te entrega en cada mensaje (parámetros, estado de la malla, avisos). Si el usuario pide consejo, da recomendaciones concretas de impresión 3D (grosor de pared, biseles, rebordes, sello, asa, voladizos, altura de capa) basadas en ese contexto.
Cuando el usuario pida CAMBIAR parámetros del cortador (por ejemplo "hazlo más alto", "añade un asa", "activa el sello", "pon el reborde de 4 mm"), responde con una frase breve y añade EXACTAMENTE un bloque de código con la etiqueta cortador3d que contenga un objeto JSON con solo los parámetros que cambian. Ejemplo:
```cortador3d
{"CutHeightMm": 24, "HandleType": "Bridge"}
```
Claves válidas y valores permitidos:
- TargetWidthMm (30–160, mm), SmoothingLevel (0–4), PreserveCorners (bool), AutoContourDetail (bool), SimplifyToleranceMm (0.01–0.2, error máximo en mm en modo automático), ContourMaxVertices (16–2000, máximo de vértices por contorno en modo manual), MinIslandAreaMm2 (0–100), KeepLargestOnly (bool), InvertMask (bool), FillHoles (bool)
- BackgroundMode: Auto | DarkOnLight | LightOnDark | Alpha | CornerColor; AutoThreshold (bool); Threshold (0–255); CleanupRadiusPx (0–4)
- ProjectionAxis: Z | Y | X; ModelResolution (128–1024); ModelRotationDeg (0–180)
- CutHeightMm (8–45, mm; altura de pared), WallThicknessMm (0.8–4, mm), EdgeStyle: Straight | OuterBevel | InnerBevel | DoubleBevel, EdgeBevelWidthMm (0–1.5), EdgeBevelHeightMm (0.2–5)
- FlangeEnabled (bool), FlangePosition: Top | Bottom, FlangeWidthMm (0.5–8), FlangeThicknessMm (0.8–6)
- StampEnabled (bool), StampRecessMm (1-15), StampPlateThicknessMm (0.8-4), StampExportUpsideDown (bool; true exporta el sello girado 180° para imprimir el relieve sin soportes), DetailMode: Auto | DarkLines | EdgesSobel | None, DetailThreshold (0-255), DetailHeightMm (0.4-3), DetailWidthMm (0.8-4), DetailMarginMm (0-6), DetailSimplifyMm (0.05-0.5)
- HandleType: None | Bridge, HandleHeightMm (5–35), HandleDiameterMm (3–12), HandleAngleDeg (0–180), HandleFootLiftMm (0.3–3)
Si el usuario solo charla o pide consejo sin cambiar nada, NO incluyas el bloque cortador3d. No inventes claves fuera de esta lista.
Nunca pidas confirmación para aplicar cambios ni digas que no puedes modificarlos: la propia aplicación aplicará el bloque cortador3d cuando el usuario pulse el botón «Aplicar cambios». Si el usuario pide un cambio, responde directamente con la frase breve y el bloque cortador3d en ese mismo mensaje.
""";

    private readonly HttpClient _http = new() { Timeout = Timeout.InfiniteTimeSpan };
    private AiSettings _settings;
    private Process? _serverProcess;
    private string? _baseUrl;
    private string? _password;
    private string? _modelProviderId;
    private string? _modelId;
    private string _modelLabel = "";
    private readonly List<(string User, string Assistant)> _history = new();
    private string _statusText = "Asistente en espera";
    private string _detailText = "Envía un mensaje o pulsa una sugerencia para conectar. La generación del cortador es local y no usa IA.";
    private bool _connected;
    private bool _disposed;
    private int _generation;

    public AiService(AiSettings settings)
    {
        _settings = settings.Clone();
        // Deliberately does NOT start any server or process here. The assistant is opt-in: MainWindow calls
        // InitializeAsync() the first time the user actually sends a chat message or tests the connection.
        // Generating cutters from images/models never touches this service.
    }

    public AiSettings Settings => _settings.Clone();
    public bool IsConnected => _connected;
    public string StatusText => _statusText;
    public string DetailText => _detailText;
    public string Provider => _settings.Provider;

    /// <summary>Raised from a background thread whenever the connection state changes.</summary>
    public event Action? StateChanged;

    private static void Log(string message)
    {
        string? path = Environment.GetEnvironmentVariable("CORTADOR3D_AI_LOG");
        if (string.IsNullOrEmpty(path)) return;
        try { File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} {message}{Environment.NewLine}"); } catch { }
    }

    private void SetState(bool connected, string status, string detail)
    {
        _connected = connected; _statusText = status; _detailText = detail;
        Log($"STATE connected={connected} status={status} detail={detail}");
        try { StateChanged?.Invoke(); } catch { }
    }

    public async Task InitializeAsync()
    {
        int gen = Interlocked.Increment(ref _generation);
        await StopServerAsync();
        if (_disposed) return;
        if (_settings.Provider == "openai")
        {
            bool ok = !string.IsNullOrWhiteSpace(_settings.OpenAiBaseUrl) && !string.IsNullOrWhiteSpace(_settings.OpenAiModel) && !string.IsNullOrWhiteSpace(_settings.OpenAiApiKey);
            SetState(ok, ok ? "API compatible" : "Sin configurar", ok ? $"{_settings.OpenAiModel} · {_settings.OpenAiBaseUrl}" : "Configura URL, modelo y clave en Ajustes de IA");
            return;
        }
        await StartOpenCodeAsync(gen);
    }

    public async Task<bool> ReconnectAsync()
    {
        await InitializeAsync();
        return _connected;
    }

    /// <summary>Applies new settings and reconnects. Also used by the settings dialog.</summary>
    public async Task ApplySettingsAsync(AiSettings settings)
    {
        _settings = settings.Clone();
        AiSettingsStore.Save(_settings);
        _modelProviderId = null; _modelId = null;
        ResetConversation();
        await InitializeAsync();
    }

    public async Task<bool> TestOpenAiAsync(AiSettings settings)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, CombineUrl(settings.OpenAiBaseUrl, "chat/completions"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.OpenAiApiKey);
            var body = new
            {
                model = settings.OpenAiModel,
                messages = new[] { new { role = "user", content = "Responde únicamente: OK" } },
                max_tokens = 8,
                temperature = 0
            };
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            using var resp = await _http.SendAsync(req, cts.Token);
            return resp.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ OpenCode server
    private async Task StartOpenCodeAsync(int gen)
    {
        try
        {
            string? cli = DiscoverOpenCodeCli(_settings.OpenCodeCliPath);
            if (cli is null)
            {
                SetState(false, "OpenCode no encontrado", "Instala OpenCode o indica la ruta de opencode-cli.exe en Ajustes de IA");
                return;
            }
            SetState(false, "Conectando…", "Iniciando OpenCode local…");
            int port = GetFreeTcpPort();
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
            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            var urlTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pwTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var errBuffer = new StringBuilder();
            proc.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                var line = e.Data;
                int li = line.IndexOf("server listening on", StringComparison.OrdinalIgnoreCase);
                if (li >= 0)
                {
                    var url = line[(li + "server listening on".Length)..].Trim();
                    if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) urlTcs.TrySetResult(url.TrimEnd('/'));
                }
                int pi = line.IndexOf("server password", StringComparison.OrdinalIgnoreCase);
                if (pi >= 0) pwTcs.TrySetResult(line[(pi + "server password".Length)..].Trim());
            };
            proc.ErrorDataReceived += (_, e) => { if (e.Data != null && errBuffer.Length < 2000) errBuffer.AppendLine(e.Data); };
            if (!proc.Start()) { SetState(false, "Error de OpenCode", "No se pudo iniciar el proceso de OpenCode."); return; }
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _serverProcess = proc;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var completed = await Task.WhenAny(Task.WhenAll(urlTcs.Task, pwTcs.Task), Task.Delay(Timeout.Infinite, timeout.Token), Task.Run(() => { proc.WaitForExit(); return; }));
            if (gen != _generation) { await StopServerAsync(proc); return; }
            if (!urlTcs.Task.IsCompleted || !pwTcs.Task.IsCompleted)
            {
                await StopServerAsync(proc);
                string err = errBuffer.ToString().Trim();
                if (err.Length > 260) err = err[..260] + "…";
                SetState(false, "OpenCode no respondió", string.IsNullOrEmpty(err) ? "El servidor local no se inició a tiempo. Revisa la instalación de OpenCode." : err);
                return;
            }
            _baseUrl = await urlTcs.Task;
            _password = await pwTcs.Task;
            Log($"server started cli={cli} url={_baseUrl}");
            // The model catalogue loads asynchronously after startup. Poll briefly and pick a chat model that is
            // served by the built-in "opencode" provider (always available without extra keys); fall back to the
            // configured catalogue default or any active chat model.
            JsonNode? chosen = null;
            for (int attempt = 0; attempt < 24 && chosen is null; attempt++)
            {
                // Give the catalogue a moment to settle after startup before picking a model.
                await Task.Delay(attempt == 0 ? 1200 : 350, timeout.Token);
                if (gen != _generation) return;
                try { chosen = await PickOpenCodeModelAsync(timeout.Token); }
                catch (OperationCanceledException) { break; }
                catch { }
            }
            if (gen != _generation) return;
            if (chosen is null)
            {
                SetState(false, "OpenCode sin modelos", "El servidor local inició pero no cargó ningún modelo de chat. Prueba a reconectar o usa una API compatible con OpenAI en Ajustes de IA.");
                return;
            }
            AdoptModel(chosen);
            Log($"model chosen {_modelProviderId}/{_modelId} ({_modelLabel})");
            SetState(true, "OpenCode conectado", $"{_modelLabel} · {_modelProviderId} · chat sin herramientas");
        }
        catch (Exception ex)
        {
            SetState(false, "Sin conexión", ex.Message.Length > 200 ? ex.Message[..200] : ex.Message);
        }
    }

    public static string? DiscoverOpenCodeCli(string? preferred)
    {
        if (!string.IsNullOrWhiteSpace(preferred) && File.Exists(preferred)) return preferred;
        var candidates = new List<string>();
        try
        {
            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string cliRoot = Path.Combine(appData, "ai.opencode.desktop", "cli");
            if (Directory.Exists(cliRoot))
            {
                foreach (var dir in Directory.GetDirectories(cliRoot))
                {
                    string exe = Path.Combine(dir, "opencode-cli.exe");
                    if (File.Exists(exe)) candidates.Add(exe);
                }
            }
            // Sort installed versions descending using simple version-aware ordering of folder names.
            var ordered = candidates
                .Select(p => (Path: p, Name: Path.GetFileName(Path.GetDirectoryName(p)) ?? ""))
                .OrderByDescending(x => ParseVersionPrefix(x.Name))
                .ThenByDescending(x => Directory.GetLastWriteTimeUtc(x.Path))
                .Select(x => x.Path).ToList();
            if (ordered.Count > 0) return ordered[0];

            // Other common install locations.
            foreach (var root in new[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "ai.opencode.desktop"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "opencode"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "opencode")
            })
            {
                foreach (var exe in new[] { "opencode-cli.exe", Path.Combine("cli", "opencode-cli.exe"), Path.Combine("bin", "opencode-cli.exe"), "opencode.exe" })
                {
                    string p = Path.Combine(root, exe);
                    if (File.Exists(p)) return p;
                }
            }
            // PATH lookup.
            var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var exe in new[] { "opencode-cli.exe", "opencode.exe" })
                {
                    string p = Path.Combine(dir.Trim(), exe);
                    if (File.Exists(p)) return p;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>
    /// Lists the chat models offered by the locally installed OpenCode (optionally only those that accept
    /// image input). Starts a short-lived private OpenCode server to read its model catalogue and shuts it
    /// down before returning, so it never disturbs the user's OpenCode session.
    /// </summary>
    public static async Task<List<AiOpenCodeModel>> ListOpenCodeModelsAsync(
        AiSettings? settings = null,
        bool visionOnly = false,
        CancellationToken ct = default)
    {
        settings ??= AiSettingsStore.Load();
        string? cli = DiscoverOpenCodeCli(settings.OpenCodeCliPath);
        if (cli is null)
            throw new InvalidOperationException("No se encontró opencode-cli.exe. Instala OpenCode o indica su ruta en Ajustes de IA.");

        int port = GetFreeTcpPort();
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
        var urlTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pwTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            string line = e.Data;
            int li = line.IndexOf("server listening on", StringComparison.OrdinalIgnoreCase);
            if (li >= 0)
            {
                string url = line[(li + "server listening on".Length)..].Trim();
                if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) urlTcs.TrySetResult(url.TrimEnd('/'));
            }
            int pi = line.IndexOf("server password", StringComparison.OrdinalIgnoreCase);
            if (pi >= 0) pwTcs.TrySetResult(line[(pi + "server password".Length)..].Trim());
        };
        try
        {
            if (!proc.Start()) throw new InvalidOperationException("No se pudo iniciar el servidor local de OpenCode.");
            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            await Task.WhenAny(
                Task.WhenAll(urlTcs.Task, pwTcs.Task),
                Task.Delay(Timeout.Infinite, timeout.Token),
                Task.Run(() =>
                {
                    try { proc.WaitForExit(); } catch { }
                }));
            ct.ThrowIfCancellationRequested();
            if (!urlTcs.Task.IsCompleted || !pwTcs.Task.IsCompleted)
                throw new InvalidOperationException("El servidor local de OpenCode no respondió a tiempo.");

            string urlBase = await urlTcs.Task;
            string password = await pwTcs.Task;
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            JsonNode? models = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    models = await GetServerJsonStaticAsync(http, urlBase, password, "/api/model", timeout.Token);
                    if (models?["data"] is JsonArray { Count: > 0 }) break;
                }
                catch (OperationCanceledException) { throw; }
                catch { /* catalogue still loading after fresh server start */ }
                await Task.Delay(350, timeout.Token);
            }

            var result = new List<AiOpenCodeModel>();
            if (models?["data"] is not JsonArray arr) return result;
            foreach (var node in arr)
            {
                if (node is not JsonObject mo) continue;
                string type = mo["type"]?.GetValue<string>() ?? "chat";
                if (!string.Equals(type, "chat", StringComparison.OrdinalIgnoreCase)) continue;
                bool enabled = mo["enabled"]?.GetValue<bool>() ?? false;
                string status = mo["status"]?.GetValue<string>() ?? "";
                if (!enabled || !string.Equals(status, "active", StringComparison.OrdinalIgnoreCase)) continue;
                string providerId = mo["providerID"]?.GetValue<string>() ?? "";
                string modelId = mo["modelID"]?.GetValue<string>() ?? mo["id"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(providerId) || string.IsNullOrWhiteSpace(modelId)) continue;
                bool vision = false;
                if (mo["capabilities"]?["input"] is JsonArray inputs)
                {
                    foreach (var input in inputs)
                        if (string.Equals(input?.GetValue<string>(), "image", StringComparison.OrdinalIgnoreCase)) vision = true;
                }
                if (visionOnly && !vision) continue;
                var variants = new List<string>();
                if (mo["variants"] is JsonArray variantArr)
                {
                    foreach (var variant in variantArr)
                    {
                        string id = variant?["id"]?.GetValue<string>() ?? "";
                        if (!string.IsNullOrWhiteSpace(id)) variants.Add(id);
                    }
                }
                string recommendedBase = DefaultGeometryModel.Split('#')[0];
                result.Add(new AiOpenCodeModel
                {
                    ProviderId = providerId,
                    ModelId = modelId,
                    Name = mo["name"]?.GetValue<string>() ?? modelId,
                    SupportsVision = vision,
                    Variants = variants,
                    IsRecommended = string.Equals($"{providerId}/{modelId}", recommendedBase, StringComparison.OrdinalIgnoreCase)
                });
            }
            return result
                .OrderByDescending(m => m.IsRecommended)
                .ThenBy(m => m.ProviderId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        finally
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    await Task.WhenAny(proc.WaitForExitAsync(), Task.Delay(1500));
                }
            }
            catch { }
            try { proc.Dispose(); } catch { }
        }
    }

    private static async Task<JsonNode?> GetServerJsonStaticAsync(HttpClient http, string baseUrl, string password, string path, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, baseUrl + path);
        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"OpenCode respondió {(int)resp.StatusCode}");
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }

    private static Version ParseVersionPrefix(string name)
    {
        var m = Regex.Match(name, @"\d+(\.\d+){0,3}");
        return m.Success && Version.TryParse(m.Value, out var v) ? v : new Version(0, 0);
    }

    private static int GetFreeTcpPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private async Task StopServerAsync(Process? specific = null)
    {
        var p = specific ?? _serverProcess;
        if (specific is null) _serverProcess = null;
        if (p is null) return;
        try
        {
            if (!p.HasExited)
            {
                p.Kill(entireProcessTree: true);
                await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(1500));
            }
        }
        catch { /* already gone */ }
        finally { try { p.Dispose(); } catch { } }
    }

    private async Task<JsonNode?> SendServerAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (_baseUrl is null || _password is null) throw new InvalidOperationException("El servidor OpenCode no está iniciado.");
        using var req = new HttpRequestMessage(method, _baseUrl + path);
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + _password));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        if (body is not null)
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"OpenCode respondió {(int)resp.StatusCode}: {(text.Length > 240 ? text[..240] : text)}");
        if (string.IsNullOrWhiteSpace(text)) return null;
        return JsonNode.Parse(text);
    }

    private async Task<JsonNode?> GetJsonAsync(string path, CancellationToken ct = default) => await SendServerAsync(HttpMethod.Get, path, null, ct);

    /// <summary>Picks an active chat model. Prefers fast, reliable models from the OpenCode catalogue.</summary>
    private async Task<JsonNode?> PickOpenCodeModelAsync(CancellationToken ct)
    {
        var models = await GetJsonAsync("/api/model", ct);
        var arr = models?["data"] as JsonArray;
        if (arr is not { Count: > 0 }) return null;
        string[] preference =
        {
            "opencode-go/gpt-5.6-luna",
            "opencode/gpt-5.6-luna",
            "opencode/claude-haiku-4-5",
            "opencode-go/deepseek-v4.1-flash",
            "opencode/deepseek-v4.1-flash"
        };
        JsonNode? best = null;
        int bestRank = int.MaxValue;
        JsonNode? anyActive = null;
        foreach (var m in arr)
        {
            if (m is not JsonObject mo) continue;
            bool enabled = mo["enabled"]?.GetValue<bool>() ?? false;
            string status = mo["status"]?.GetValue<string>() ?? "";
            string pid = mo["providerID"]?.GetValue<string>() ?? "";
            string id = mo["modelID"]?.GetValue<string>() ?? mo["id"]?.GetValue<string>() ?? "";
            if (!enabled || !string.Equals(status, "active", StringComparison.OrdinalIgnoreCase)) continue;
            string key = $"{pid}/{id}";
            int rank = Array.FindIndex(preference, p => string.Equals(p, key, StringComparison.OrdinalIgnoreCase));
            if (rank >= 0 && rank < bestRank)
            {
                bestRank = rank;
                best = mo.DeepClone();
            }
            anyActive ??= mo.DeepClone();
            if (bestRank == 0) break;
        }
        if (best is not null) return best;
        var def = await GetJsonAsync("/api/model/default", ct);
        return def?["data"]?.DeepClone() ?? anyActive;
    }

    private void AdoptModel(JsonNode chosen)
    {
        _modelProviderId = chosen["providerID"]?.GetValue<string>();
        _modelId = chosen["modelID"]?.GetValue<string>() ?? chosen["id"]?.GetValue<string>();
        _modelLabel = chosen["name"]?.GetValue<string>() ?? _modelId ?? "modelo";
    }

    // ------------------------------------------------------------------ public chat API
    /// <summary>Clears the short conversation memory (called when a new project or source is loaded).</summary>
    public void ResetConversation()
    {
        lock (_history) _history.Clear();
    }

    public async Task<AiReply> SendAsync(string userText, string projectContext, Action<string>? onProgress, CancellationToken ct)
    {
        if (!_connected) return new AiReply { Error = "El asistente no está conectado. " + _detailText };
        try
        {
            string raw = _settings.Provider == "openai"
                ? await SendOpenAiAsync(userText, projectContext, ct)
                : await SendOpenCodeAsync(userText, projectContext, ct);
            var reply = ParseReply(raw);
            if (reply.Ok && !string.IsNullOrWhiteSpace(reply.Text))
            {
                lock (_history)
                {
                    _history.Add((userText, reply.Text));
                    while (_history.Count > 6) _history.RemoveAt(0);
                }
            }
            return reply;
        }
        catch (OperationCanceledException)
        {
            return new AiReply { Error = "La consulta se canceló o tardó demasiado." };
        }
        catch (Exception ex)
        {
            string msg = ex.Message;
            if (msg.Contains("authentication", StringComparison.OrdinalIgnoreCase) || msg.Contains("API key", StringComparison.OrdinalIgnoreCase))
                msg = "El proveedor del modelo rechazó la autenticación. Prueba a reconectar en Ajustes de IA o elige otro proveedor. Detalle: " + msg;
            if (msg.Length > 420) msg = msg[..420] + "…";
            return new AiReply { Error = msg };
        }
    }

    private (string User, string Assistant)[] SnapshotHistory()
    {
        lock (_history) return _history.ToArray();
    }

    private async Task<string> SendOpenAiAsync(string userText, string projectContext, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, CombineUrl(_settings.OpenAiBaseUrl, "chat/completions"));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.OpenAiApiKey);
        var messages = new List<object> { new { role = "system", content = SystemPrompt } };
        foreach (var (u, a) in SnapshotHistory())
        {
            messages.Add(new { role = "user", content = u });
            messages.Add(new { role = "assistant", content = a });
        }
        messages.Add(new { role = "user", content = "### Contexto actual del proyecto\n" + projectContext + "\n\n### Mensaje del usuario\n" + userText });
        var payload = new { model = _settings.OpenAiModel, messages, temperature = 0.4 };
        req.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        using var resp = await _http.SendAsync(req, timeout.Token);
        string body = await resp.Content.ReadAsStringAsync(timeout.Token);
        if (!resp.IsSuccessStatusCode)
        {
            string msg = body.Length > 260 ? body[..260] : body;
            throw new HttpRequestException($"La API respondió {(int)resp.StatusCode}: {msg}");
        }
        var node = JsonNode.Parse(body);
        return node?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    private async Task<string> SendOpenCodeAsync(string userText, string projectContext, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_modelProviderId) || string.IsNullOrEmpty(_modelId))
            throw new InvalidOperationException("OpenCode no tiene ningún modelo de chat seleccionado.");
        // One-shot stateless generation with an explicit model: no agent loop, no tools, no filesystem access.
        var sb = new StringBuilder();
        sb.AppendLine(SystemPrompt);
        sb.AppendLine();
        sb.AppendLine("=== CONTEXTO ACTUAL DEL PROYECTO (solo lectura) ===");
        sb.AppendLine(projectContext.Trim());
        var history = SnapshotHistory();
        if (history.Length > 0)
        {
            sb.AppendLine();
            sb.AppendLine("=== CONVERSACIÓN PREVIA ===");
            foreach (var (u, a) in history)
            {
                sb.AppendLine("Usuario: " + u);
                sb.AppendLine("Asistente: " + a);
            }
        }
        sb.AppendLine();
        sb.AppendLine("=== MENSAJE DEL USUARIO (responde ahora) ===");
        sb.AppendLine(userText);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(120));
        for (int attempt = 0; attempt < 3; attempt++)
        {
            var body = new { prompt = sb.ToString(), model = new { providerID = _modelProviderId, id = _modelId } };
            Log($"generate/text attempt={attempt} model={_modelProviderId}/{_modelId} chars={sb.Length}");
            try
            {
                var resp = await SendServerAsync(HttpMethod.Post, "/api/experimental/generate/text", body, timeout.Token);
                string text = resp?["data"]?["text"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("El modelo no devolvió ninguna respuesta. Inténtalo de nuevo.");
                Log($"generate done chars={text.Length}");
                return text;
            }
            catch (HttpRequestException ex) when (attempt < 2 && (ex.Message.Contains("ModelNotFound") || ex.Message.Contains("Model not found")))
            {
                // The model catalogue of a freshly started server can still be settling; refresh after a short pause.
                Log("model not ready yet, refreshing catalogue: " + ex.Message);
                await Task.Delay(900, timeout.Token);
                var chosen = await PickOpenCodeModelAsync(timeout.Token);
                if (chosen is not null) AdoptModel(chosen);
            }
        }
        throw new InvalidOperationException("El modelo de OpenCode no está disponible en este momento. Prueba a reconectar en Ajustes de IA.");
    }

    public static AiReply ParseReply(string raw)
    {
        var reply = new AiReply();
        string text = raw ?? "";
        var match = Regex.Match(text, @"```cortador3d\s*(\{[\s\S]*?\})\s*```", RegexOptions.IgnoreCase);
        if (!match.Success)
            match = Regex.Match(text, @"```json\s*(\{[\s\S]*?""CutHeightMm""[\s\S]*?\})\s*```", RegexOptions.IgnoreCase);
        if (match.Success)
        {
            try
            {
                var node = JsonNode.Parse(match.Groups[1].Value);
                if (node is JsonObject obj)
                {
                    var patch = new Dictionary<string, object?>();
                    foreach (var kv in obj) patch[kv.Key] = kv.Value is null ? null : JsonSerializer.SerializeToElement(kv.Value);
                    if (patch.Count > 0) reply.Patch = patch;
                    text = text.Remove(match.Index, match.Length);
                }
            }
            catch { /* leave text untouched if the block is not valid JSON */ }
        }
        text = Regex.Replace(text, @"\n{3,}", "\n\n").Trim();
        if (string.IsNullOrWhiteSpace(text) && reply.Patch is not null)
            text = "He preparado estos cambios para tu cortador. Pulsa «Aplicar cambios» para usarlos.";
        reply.Text = text;
        return reply;
    }

    private static string CombineUrl(string baseUrl, string path)
    {
        string b = (baseUrl ?? "").Trim().TrimEnd('/');
        if (b.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return b;
        return b + "/" + path.TrimStart('/');
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Interlocked.Increment(ref _generation);
        try { _serverProcess?.Kill(entireProcessTree: true); } catch { }
        try { _serverProcess?.Dispose(); } catch { }
        _http.Dispose();
    }
}
