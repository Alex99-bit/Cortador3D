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

public sealed partial class AiService
{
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
            var server = OpenCodeServer.TryStart(cli, GetFreeTcpPort());
            if (server is null)
            {
                SetState(false, "Error de OpenCode", "No se pudo iniciar el proceso de OpenCode.");
                return;
            }
            _server = server;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            bool ready = await server.WaitForReadyAsync(timeout.Token);
            if (gen != _generation)
            {
                await StopServerAsync(server);
                return;
            }
            if (!ready)
            {
                string err = server.ErrorText;
                await StopServerAsync(server);
                if (err.Length > 260) err = err[..260] + "…";
                SetState(false, "OpenCode no respondió", string.IsNullOrEmpty(err) ? "El servidor local no se inició a tiempo. Revisa la instalación de OpenCode." : err);
                return;
            }
            _baseUrl = server.BaseUrl;
            _password = server.Password;
            AiLog.Write($"server started cli={cli} url={_baseUrl}");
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
            AiLog.Write($"model chosen {_modelProviderId}/{_modelId} ({_modelLabel})");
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

        var server = OpenCodeServer.TryStart(cli, GetFreeTcpPort())
            ?? throw new InvalidOperationException("No se pudo iniciar el servidor local de OpenCode.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            bool ready = await server.WaitForReadyAsync(timeout.Token);
            ct.ThrowIfCancellationRequested();
            if (!ready)
                throw new InvalidOperationException("El servidor local de OpenCode no respondió a tiempo.");

            string urlBase = server.BaseUrl!;
            string password = server.Password!;
            using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            JsonNode? models = null;
            for (int attempt = 0; attempt < 40; attempt++)
            {
                try
                {
                    models = await SendServerJsonAsync(http, urlBase, password, HttpMethod.Get, "/api/model", null, timeout.Token);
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
            await server.StopAsync();
        }
    }

    private static async Task<JsonNode?> SendServerJsonAsync(
        HttpClient http, string baseUrl, string password, HttpMethod method, string path,
        object? body, CancellationToken ct, bool includeErrorBody = false)
    {
        using var req = new HttpRequestMessage(method, baseUrl + path);
        string token = Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + password));
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
        if (body is not null)
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        string text = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            if (includeErrorBody)
                throw new HttpRequestException($"OpenCode respondió {(int)resp.StatusCode}: {(text.Length > 240 ? text[..240] : text)}");
            throw new HttpRequestException($"OpenCode respondió {(int)resp.StatusCode}");
        }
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

    private async Task StopServerAsync(OpenCodeServer? specific = null)
    {
        var server = specific ?? _server;
        if (specific is null) _server = null;
        if (server is null) return;
        if (ReferenceEquals(_server, server)) _server = null;
        await server.StopAsync();
    }

    private async Task<JsonNode?> SendServerAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (_baseUrl is null || _password is null) throw new InvalidOperationException("El servidor OpenCode no está iniciado.");
        return await SendServerJsonAsync(_http, _baseUrl, _password, method, path, body, ct, includeErrorBody: true);
    }

    private async Task<JsonNode?> GetJsonAsync(string path, CancellationToken ct = default) =>
        await SendServerAsync(HttpMethod.Get, path, null, ct);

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
}
