using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Cortador3D.Controls;
using Cortador3D.Models;
using Cortador3D.Services;
using Microsoft.Win32;

namespace Cortador3D;

public partial class MainWindow
{
    // ================================================================== viewport toolbar
    private void ViewTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_initialized || Viewport3DControl == null) return;
        bool is2D = ViewTabs.SelectedIndex == 1;
        Viewport3DControl.Visibility = is2D ? Visibility.Collapsed : Visibility.Visible;
        ContourPreviewControl.Visibility = is2D ? Visibility.Visible : Visibility.Collapsed;
        ViewLegend.Visibility = is2D || _shape == null ? Visibility.Collapsed : Visibility.Visible;
        if (is2D) ToolbarHint.Text = "Vista en planta con cotas  ·  la banda dorada representa la pared del cortador";
        else ToolbarHint.Text = "Arrastra para orbitar  ·  Rueda para zoom  ·  Clic derecho para mover";
        if (GridToggle != null) GridToggle.Visibility = is2D ? Visibility.Collapsed : Visibility.Visible;
        if (ViewReliefButton != null && _result != null)
            ViewReliefButton.Visibility = !is2D && _result.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail) ? Visibility.Visible : Visibility.Collapsed;
    }

    private void GridToggle_Click(object sender, RoutedEventArgs e)
    {
        Viewport3DControl.ShowGrid = GridToggle.IsChecked == true;
    }

    private void FitView_Click(object sender, RoutedEventArgs e) => Viewport3DControl.Fit();

    private void ViewRelief_Click(object sender, RoutedEventArgs e)
    {
        if (ViewTabs.SelectedIndex != 0) ViewTabs.SelectedIndex = 0;
        Viewport3DControl.ViewFromBelow();
        ShowToast("Vista desde abajo: el relieve del sello es la zona clara. Pulsa «Centrar» para volver a la vista normal.", "", true);
    }

    // ================================================================== banner / toast
    private void ShowBanner(string text, bool isError)
    {
        MessageText.Text = text;
        if (isError)
        {
            MessageBanner.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x32, 0x1D, 0x20));
            MessageBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(0x7A, 0x3A, 0x40));
            MessageIcon.Data = (Geometry)FindResource("IconWarning");
            MessageIcon.Stroke = (Brush)FindResource("DangerBrush");
        }
        else
        {
            MessageBanner.Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x2F, 0x28, 0x18));
            MessageBanner.BorderBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x54, 0x26));
            MessageIcon.Data = (Geometry)FindResource("IconInfo");
            MessageIcon.Stroke = (Brush)FindResource("AccentBrush");
        }
        MessageBanner.Visibility = Visibility.Visible;
    }

    private void ForgetBanner()
    {
        if (!_showBusyRequested) MessageBanner.Visibility = Visibility.Collapsed;
        _bannerDismissed = false;
    }

    private void DismissBanner_Click(object sender, RoutedEventArgs e)
    {
        _bannerDismissed = true;
        MessageBanner.Visibility = Visibility.Collapsed;
    }

    private void ShowToast(string text, string pathOrFolder, bool success)
    {
        ToastText.Text = text;
        _toastActionTarget = pathOrFolder;
        ToastActionButton.Visibility = string.IsNullOrEmpty(pathOrFolder) ? Visibility.Collapsed : Visibility.Visible;
        ToastIcon.Data = (Geometry)FindResource(success ? "IconCheck" : "IconInfo");
        ToastIcon.Stroke = (Brush)FindResource(success ? "SuccessBrush" : "AccentBrush");
        Toast.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        Toast.Visibility = Visibility.Collapsed;
    }

    private void ToastClose_Click(object sender, RoutedEventArgs e) => HideToast();

    private void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_toastActionTarget)) return;
        try
        {
            if (File.Exists(_toastActionTarget))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_toastActionTarget}\"") { UseShellExecute = true });
            else if (Directory.Exists(_toastActionTarget))
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_toastActionTarget}\"") { UseShellExecute = true });
        }
        catch { }
    }

    // ================================================================== drag & drop
    private void Window_DragEnter(object sender, DragEventArgs e) => HandleDrag(e, true);
    private void Window_DragLeave(object sender, DragEventArgs e) => HandleDrag(e, false);
    private void DropZone_DragEnter(object sender, DragEventArgs e) => HandleDrag(e, true);
    private void DropZone_DragLeave(object sender, DragEventArgs e) => HandleDrag(e, false);
    private void Window_Drop(object sender, DragEventArgs e) => HandleDrop(e);
    private void DropZone_Drop(object sender, DragEventArgs e) => HandleDrop(e);

    private static string? FirstDroppedFile(DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return null;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) return files[0];
        return null;
    }

    private void HandleDrag(DragEventArgs e, bool entering)
    {
        string? file = FirstDroppedFile(e);
        if (file != null)
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        DropZone.BorderBrush = new SolidColorBrush(entering && file != null ? Color.FromRgb(0xF5, 0xA5, 0x24) : Color.FromRgb(0x3A, 0x3E, 0x4A));
    }

    private async void HandleDrop(DragEventArgs e)
    {
        DropZone.BorderBrush = new SolidColorBrush(Color.FromRgb(0x3A, 0x3E, 0x4A));
        string? file = FirstDroppedFile(e);
        if (file is null) return;
        e.Handled = true;
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext == ProjectStore.Extension)
        {
            await LoadProjectAsync(file);
            return;
        }
        await LoadSourceAsync(file, markDirty: false);
    }

    // ================================================================== window chrome / shortcuts
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        try { DragMove(); } catch { }
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (MaximizeIcon == null) return;
        bool max = WindowState == WindowState.Maximized;
        MaximizeIcon.Data = (Geometry)FindResource(max ? "IconRestore" : "IconMaximize");
        WindowBorder.Margin = max ? new Thickness(7) : new Thickness(0);
        WindowBorder.BorderThickness = max ? new Thickness(0) : new Thickness(1);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (ModalOverlay.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) CloseAiSettings_Click(this, new RoutedEventArgs());
            return;
        }
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.S: SaveProject(forceDialog: false); e.Handled = true; break;
                case Key.O: OpenProject_Click(this, new RoutedEventArgs()); e.Handled = true; break;
                case Key.E: ExportWithDialog("stl"); e.Handled = true; break;
                case Key.I: ImportImage_Click(this, new RoutedEventArgs()); e.Handled = true; break;
                case Key.M: ImportModel_Click(this, new RoutedEventArgs()); e.Handled = true; break;
            }
        }
        else if (e.Key == Key.F5)
        {
            _buildTimer.Stop();
            _ = BuildNowAsync();
            e.Handled = true;
        }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        try { _aiGeomCts?.Cancel(); } catch { }
        if (_forceClose) { ShutdownAi(); return; }
        if (_dirty)
        {
            var res = MessageBox.Show(this, "Hay cambios sin guardar. ¿Quieres guardarlos antes de cerrar?", "Cortador3D Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) { e.Cancel = true; return; }
            if (res == MessageBoxResult.Yes)
            {
                if (!SaveProject(forceDialog: false)) { e.Cancel = true; return; }
            }
        }
        _forceClose = true;
        ShutdownAi();
    }

    // ================================================================== AI context (project content)
    private string BuildProjectContext()
    {
        var sb = new System.Text.StringBuilder();
        if (_sourceKind == SourceKind.None || _shape is null)
        {
            sb.AppendLine("No hay ninguna fuente cargada todavía (ni imagen ni modelo 3D).");
        }
        else
        {
            if (_sourceKind == SourceKind.Prompt)
                sb.AppendLine("Fuente: diseño generado o modificado mediante prompt, sin archivo de referencia.");
            else
                sb.AppendLine($"Fuente: {(_sourceKind == SourceKind.Image ? "imagen" : "modelo 3D")} «{Path.GetFileName(_sourcePath)}».");
            sb.AppendLine($"Figura: {_shape.WidthMm:0.0} × {_shape.HeightMm:0.0} mm; contornos exteriores: {_shape.Loops.Count(l => !l.IsHole)}; huecos: {_shape.Loops.Count(l => l.IsHole)}; trazos de detalle extraídos: {_shape.DetailLines.Count}.");
        }
        try
        {
            var json = JsonSerializer.Serialize(_config.ToContextDictionary(), new JsonSerializerOptions { WriteIndented = false });
            sb.AppendLine("Parámetros actuales del cortador (JSON): " + json);
        }
        catch { }
        if (_result != null)
        {
            var s = _result.Stats;
            var v = _result.Validation;
            sb.AppendLine($"Malla generada: {s.TriangleCount} triángulos, {s.WidthMm:0.0} × {s.DepthMm:0.0} × {s.HeightMm:0.0} mm, volumen {s.VolumeCm3:0.0} cm³, peso aproximado en PLA macizo {s.ApproxWeightGrams:0} g, estanca={(v.IsValid ? "sí" : "no")}.");
            if (_result.Diagnostics.Count > 0) sb.AppendLine("Avisos del generador: " + string.Join(" | ", _result.Diagnostics));
        }
        if (!string.IsNullOrEmpty(_lastBuildError)) sb.AppendLine("ERROR con los parámetros actuales (no se pudo generar la malla): " + _lastBuildError);
        return sb.ToString();
    }
}
