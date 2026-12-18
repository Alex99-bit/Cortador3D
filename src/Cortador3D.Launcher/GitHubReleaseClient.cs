using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cortador3D.Launcher;

internal sealed class GitHubReleaseClient
{
    public const string ReleasesPage = "https://github.com/Alex99-bit/Cortador3D/releases";
    private const string LatestApi = "https://api.github.com/repos/Alex99-bit/Cortador3D/releases/latest";
    private const long MaxDownloadBytes = 500_000_000;
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Cortador3D-Launcher", "1.1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    public async Task<ReleaseInfo> GetLatestAsync(CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(LatestApi, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new InvalidOperationException("Todavía no hay una versión publicada en GitHub Releases.");
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var release = await JsonSerializer.DeserializeAsync<GitHubRelease>(stream, cancellationToken: cancellationToken)
                      ?? throw new InvalidDataException("GitHub devolvió información de versión vacía.");
        if (release.Draft || release.Prerelease)
            throw new InvalidDataException("GitHub devolvió una versión que no es una release estable.");

        Version version = ParseVersion(release.TagName);
        var assets = release.Assets.Select(a => new ReleaseAssetInfo(a.Name, a.BrowserDownloadUrl, a.Digest))
            .ToList();
        return new ReleaseInfo(version, release.TagName, release.Name ?? release.TagName,
            release.HtmlUrl, release.Body ?? "", assets);
    }

    public async Task DownloadAsync(
        string url,
        string destination,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        long? total = response.Content.Headers.ContentLength;
        if (total is > MaxDownloadBytes)
            throw new InvalidDataException("El archivo de instalación supera el límite de descarga de 500 MB.");

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true);
        var buffer = new byte[128 * 1024];
        long received = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (received + read > MaxDownloadBytes)
                throw new InvalidDataException("El archivo de instalación supera el límite de descarga de 500 MB.");
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            received += read;
            if (total.HasValue && total.Value > 0)
                progress?.Report(Math.Clamp((double)received / total.Value, 0, 1));
        }
        await output.FlushAsync(cancellationToken);
        progress?.Report(1);
    }

    public async Task<string> DownloadTextAsync(string url, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(url, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static Version ParseVersion(string tag)
    {
        string value = tag.Trim();
        if (value.StartsWith('v') || value.StartsWith('V')) value = value[1..];
        if (!Version.TryParse(value, out var version) || version.Build < 0 || version.Revision >= 0)
            throw new InvalidDataException($"La versión «{tag}» no tiene un formato compatible (se espera v1.2.3).");
        return version;
    }

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")] public string TagName { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("html_url")] public string HtmlUrl { get; set; } = ReleasesPage;
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = new();
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
        [JsonPropertyName("digest")] public string? Digest { get; set; }
    }
}

internal sealed record ReleaseAssetInfo(string Name, string DownloadUrl, string? Digest);

internal sealed record ReleaseInfo(
    Version Version,
    string Tag,
    string Name,
    string PageUrl,
    string Notes,
    IReadOnlyList<ReleaseAssetInfo> Assets);
