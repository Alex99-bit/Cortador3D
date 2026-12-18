using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Cortador3D.Services;

/// <summary>
/// Connects the app to the assistant. Preferred mode starts a private OpenCode server from the locally
/// installed OpenCode CLI (the same service that powers the user's OpenCode app); a generic
/// OpenAI-compatible HTTP endpoint is available as a fallback.
/// </summary>
public sealed partial class AiService : IDisposable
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
    private OpenCodeServer? _server;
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

    private void SetState(bool connected, string status, string detail)
    {
        _connected = connected; _statusText = status; _detailText = detail;
        AiLog.Write($"STATE connected={connected} status={status} detail={detail}");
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
            AiLog.Write($"generate/text attempt={attempt} model={_modelProviderId}/{_modelId} chars={sb.Length}");
            try
            {
                var resp = await SendServerAsync(HttpMethod.Post, "/api/experimental/generate/text", body, timeout.Token);
                string text = resp?["data"]?["text"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("El modelo no devolvió ninguna respuesta. Inténtalo de nuevo.");
                AiLog.Write($"generate done chars={text.Length}");
                return text;
            }
            catch (HttpRequestException ex) when (attempt < 2 && (ex.Message.Contains("ModelNotFound") || ex.Message.Contains("Model not found")))
            {
                // The model catalogue of a freshly started server can still be settling; refresh after a short pause.
                AiLog.Write("model not ready yet, refreshing catalogue: " + ex.Message);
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
        try { _server?.Dispose(); } catch { }
        _server = null;
        _http.Dispose();
    }
}
