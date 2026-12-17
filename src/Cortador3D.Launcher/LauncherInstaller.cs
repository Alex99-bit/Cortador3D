using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Cortador3D.Launcher;

internal sealed class LauncherInstaller
{
    private const long MaxArchiveBytes = 500_000_000;
    private const long MaxExpandedBytes = 1_500_000_000;
    private const int MaxArchiveEntries = 20_000;
    private readonly GitHubReleaseClient _client = new();
    private readonly string _installRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs", "Cortador3D", "Versions");

    public InstalledApp? FindInstalled()
    {
        if (!Directory.Exists(_installRoot)) return null;
        var found = new List<InstalledApp>();
        foreach (string directory in Directory.GetDirectories(_installRoot))
        {
            string exe = Path.Combine(directory, "Cortador3D.exe");
            string marker = Path.Combine(directory, "launcher-version.txt");
            if (!File.Exists(exe) || !File.Exists(marker)) continue;
            try
            {
                string text = File.ReadAllText(marker).Trim();
                if (Version.TryParse(text, out var version))
                    found.Add(new InstalledApp(version, exe, directory));
            }
            catch { }
        }
        return found.OrderByDescending(x => x.Version).FirstOrDefault();
    }

    public async Task<InstalledApp> InstallAsync(
        ReleaseInfo release,
        IProgress<InstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_installRoot);
        string archiveRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Cortador3D", "Downloads");
        Directory.CreateDirectory(archiveRoot);

        var archiveAsset = FindAppArchive(release.Assets);
        string archivePath = Path.Combine(archiveRoot, $"Cortador3D-{release.Version}.zip");
        string stagePath = Path.Combine(_installRoot, ".staging-" + Guid.NewGuid().ToString("N"));
        string finalPath = Path.Combine(_installRoot, release.Version.ToString());
        try
        {
            progress?.Report(new InstallProgress("Descargando la versión " + release.Version + "…", 0));
            await _client.DownloadAsync(archiveAsset.DownloadUrl, archivePath,
                new Progress<double>(p => progress?.Report(new InstallProgress("Descargando…", (int)(p * 65)))),
                cancellationToken);
            var info = new FileInfo(archivePath);
            if (info.Length <= 0 || info.Length > MaxArchiveBytes)
                throw new InvalidDataException("El paquete de instalación tiene un tamaño no válido.");

            progress?.Report(new InstallProgress("Verificando la descarga…", 67));
            string expectedHash = await GetExpectedHashAsync(release, archiveAsset, cancellationToken);
            string actualHash;
            await using (var file = File.OpenRead(archivePath))
            {
                byte[] hash = await SHA256.HashDataAsync(file, cancellationToken);
                actualHash = Convert.ToHexString(hash);
            }
            if (!CryptographicOperations.FixedTimeEquals(
                    Convert.FromHexString(expectedHash),
                    Convert.FromHexString(actualHash)))
                throw new InvalidDataException("La verificación SHA-256 falló. No se instalará este archivo.");

            progress?.Report(new InstallProgress("Instalando los archivos…", 70));
            ExtractSafe(archivePath, stagePath, cancellationToken);
            string appExe = Path.Combine(stagePath, "Cortador3D.exe");
            if (!File.Exists(appExe))
                throw new InvalidDataException("El paquete no contiene Cortador3D.exe en la carpeta principal.");
            await File.WriteAllTextAsync(Path.Combine(stagePath, "launcher-version.txt"),
                release.Version.ToString(), cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();
            if (Directory.Exists(finalPath))
            {
                if (File.Exists(Path.Combine(finalPath, "Cortador3D.exe")) &&
                    File.Exists(Path.Combine(finalPath, "launcher-version.txt")))
                    return new InstalledApp(release.Version, Path.Combine(finalPath, "Cortador3D.exe"), finalPath);
                throw new IOException("Ya existe una carpeta de instalación incompleta para esta versión; no se modificó.");
            }
            Directory.Move(stagePath, finalPath);
            progress?.Report(new InstallProgress("Instalación completada.", 100));
            return new InstalledApp(release.Version, Path.Combine(finalPath, "Cortador3D.exe"), finalPath);
        }
        finally
        {
            try { if (Directory.Exists(stagePath)) Directory.Delete(stagePath, recursive: true); } catch { }
            try { if (File.Exists(archivePath)) File.Delete(archivePath); } catch { }
        }
    }

    private async Task<string> GetExpectedHashAsync(
        ReleaseInfo release,
        ReleaseAssetInfo archive,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(archive.Digest))
        {
            const string prefix = "sha256:";
            if (!archive.Digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("GitHub publicó un tipo de hash no compatible para el paquete.");
            return ValidateHash(archive.Digest[prefix.Length..]);
        }

        var checksumAsset = release.Assets.FirstOrDefault(a =>
            string.Equals(a.Name, "checksums.txt", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase));
        if (checksumAsset is null)
            throw new InvalidDataException("La release no incluye la suma SHA-256 del paquete. Se canceló la instalación por seguridad.");

        string checksums = await _client.DownloadTextAsync(checksumAsset.DownloadUrl, cancellationToken);
        foreach (string line in checksums.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var match = Regex.Match(line.Trim(), @"^(?<hash>[a-fA-F0-9]{64})\s+\*?(?<file>.+?)\s*$");
            if (match.Success && string.Equals(match.Groups["file"].Value, archive.Name, StringComparison.Ordinal))
                return ValidateHash(match.Groups["hash"].Value);
        }
        throw new InvalidDataException("No se encontró la suma SHA-256 del paquete en checksums.txt.");
    }

    private static string ValidateHash(string hash)
    {
        if (!Regex.IsMatch(hash, @"\A[a-fA-F0-9]{64}\z"))
            throw new InvalidDataException("La suma SHA-256 publicada no es válida.");
        return hash.ToUpperInvariant();
    }

    private static ReleaseAssetInfo FindAppArchive(IReadOnlyList<ReleaseAssetInfo> assets)
    {
        var preferredNames = new[]
        {
            "Cortador3D-Windows-x64.zip",
            "Cortador3D-Studio-1.0-win-x64.zip"
        };
        foreach (string name in preferredNames)
        {
            var exact = assets.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }
        return assets.FirstOrDefault(a =>
                   a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                   a.Name.Contains("Cortador3D", StringComparison.OrdinalIgnoreCase) &&
                   a.Name.Contains("x64", StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidDataException("La release no contiene el paquete Cortador3D para Windows x64.");
    }

    private static void ExtractSafe(string archivePath, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(destination);
        string root = Path.GetFullPath(destination);
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(archivePath);
        if (archive.Entries.Count > MaxArchiveEntries)
            throw new InvalidDataException("El paquete contiene demasiados archivos.");

        long expanded = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = entry.FullName.Replace('\\', '/');
            string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (relative.StartsWith('/') || Path.IsPathRooted(relative) ||
                segments.Any(part => part is "." or ".." || part.Contains(':')))
                throw new InvalidDataException("El paquete contiene una ruta de archivo no permitida.");

            // Unix symlink entries are not needed by this Windows application.
            int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
                throw new InvalidDataException("El paquete contiene un enlace simbólico no permitido.");

            string outputPath = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            if (!outputPath.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El paquete intenta escribir fuera de su carpeta de instalación.");
            if (entry.Name.Length == 0)
            {
                Directory.CreateDirectory(outputPath);
                continue;
            }

            expanded = checked(expanded + entry.Length);
            if (expanded > MaxExpandedBytes)
                throw new InvalidDataException("El contenido descomprimido supera el límite de seguridad.");
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            using var input = entry.Open();
            using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }
}

internal sealed record InstalledApp(Version Version, string ExecutablePath, string DirectoryPath);
internal sealed record InstallProgress(string Message, int Percent);
