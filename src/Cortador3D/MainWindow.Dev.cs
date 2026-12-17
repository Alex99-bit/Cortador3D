using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Cortador3D;

public partial class MainWindow
{
    /// <summary>Waits until the AI backend has finished connecting (used by automation/screenshot mode).</summary>
    private async Task WaitForAiReadyAsync(int timeoutMs)
    {
        if (_ai != null && !_ai.IsConnected) await EnsureAiStartedAsync();
        int waited = 0;
        while (waited < timeoutMs && _ai != null && !_ai.IsConnected)
        {
            await Task.Delay(250);
            waited += 250;
            UpdateAiStatusUi();
        }
        await Task.Delay(400);
    }

    /// <summary>Renders the whole window UI to a PNG from inside WPF (works even when no interactive desktop capture is available).</summary>
    private void CaptureWindowToPng(string path)
    {
        try
        {
            UpdateLayout();
            var root = WindowBorder;
            int w = (int)Math.Ceiling(root.ActualWidth);
            int h = (int)Math.Ceiling(root.ActualHeight);
            if (w < 10 || h < 10) return;
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(path + ".error.txt", ex.ToString()); } catch { }
        }
    }
}
