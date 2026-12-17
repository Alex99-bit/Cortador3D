using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Cortador3D.Launcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();

        string? executable = Environment.ProcessPath;
        if (!args.Contains("--installed", StringComparer.OrdinalIgnoreCase) &&
            !string.IsNullOrWhiteSpace(executable) &&
            TryInstallLauncher(executable, out string installedPath))
        {
            try
            {
                Process.Start(new ProcessStartInfo(installedPath, "--installed") { UseShellExecute = true });
                return;
            }
            catch
            {
                // If launching the copied launcher fails, keep working from the downloaded copy.
            }
        }

        Application.Run(new LauncherForm());
    }

    private static bool TryInstallLauncher(string sourcePath, out string installedPath)
    {
        installedPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "Cortador3D", "Cortador3D.Launcher.exe");
        try
        {
            if (string.Equals(Path.GetFullPath(sourcePath), Path.GetFullPath(installedPath), StringComparison.OrdinalIgnoreCase))
                return false;

            Directory.CreateDirectory(Path.GetDirectoryName(installedPath)!);
            string tempPath = installedPath + ".new";
            File.Copy(sourcePath, tempPath, overwrite: true);
            File.Move(tempPath, installedPath, overwrite: true);
            CreateStartMenuShortcut(installedPath);
            return true;
        }
        catch
        {
            try { File.Delete(installedPath + ".new"); } catch { }
            installedPath = sourcePath;
            return false;
        }
    }

    private static void CreateStartMenuShortcut(string launcherPath)
    {
        object? shellObject = null;
        object? shortcutObject = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return;
            shellObject = Activator.CreateInstance(shellType);
            if (shellObject is null) return;
            dynamic shell = shellObject;
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.StartMenu),
                "Programs");
            Directory.CreateDirectory(folder);
            shortcutObject = shell.CreateShortcut(Path.Combine(folder, "Cortador3D Studio.lnk"));
            dynamic shortcut = shortcutObject;
            shortcut.TargetPath = launcherPath;
            shortcut.WorkingDirectory = Path.GetDirectoryName(launcherPath);
            shortcut.IconLocation = launcherPath + ",0";
            shortcut.Description = "Inicia y actualiza Cortador3D Studio";
            shortcut.Save();
        }
        catch
        {
            // Launcher installation is still usable even if Windows blocks shortcut creation.
        }
        finally
        {
            if (shortcutObject is not null && Marshal.IsComObject(shortcutObject))
                Marshal.FinalReleaseComObject(shortcutObject);
            if (shellObject is not null && Marshal.IsComObject(shellObject))
                Marshal.FinalReleaseComObject(shellObject);
        }
    }
}
