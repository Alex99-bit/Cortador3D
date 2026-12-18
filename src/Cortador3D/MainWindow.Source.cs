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
    // ================================================================== import / source actions
    private async void ImportImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Importar imagen",
            Filter = "Imágenes|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|Todos los archivos|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true) await LoadSourceAsync(dlg.FileName, markDirty: false);
    }

    private void ChangeSource_Click(object sender, RoutedEventArgs e)
    {
        if (_sourceKind == SourceKind.Model3D) ImportModel_Click(sender, e);
        else ImportImage_Click(sender, e);
    }

    private async void ImportModel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Importar modelo 3D",
            Filter = "Modelos 3D|*.stl;*.obj;*.glb|Todos los archivos|*.*",
            CheckFileExists = true
        };
        if (dlg.ShowDialog(this) == true) await LoadSourceAsync(dlg.FileName, markDirty: false);
    }

    private async void LoadExample_Click(object sender, RoutedEventArgs e)
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Samples");
        for (int attempt = 0; attempt < ExampleFiles.Length; attempt++)
        {
            string name = ExampleFiles[_exampleIndex % ExampleFiles.Length];
            _exampleIndex++;
            string path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            await LoadSourceAsync(path, markDirty: false);
            if (_result != null)
            {
                ShowToast($"Ejemplo cargado: {name}. Prueba las plantillas «Con sello» o «Con asa».", "", true);
                return;
            }
        }
        ShowBanner("No se encontraron los archivos de ejemplo en la carpeta Assets\\Samples de la aplicación.", true);
    }

    private async void RegenerateAi_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_sourcePath) || !File.Exists(_sourcePath))
        {
            ShowBanner("No hay ninguna fuente cargada para regenerar con IA.", true);
            return;
        }
        _aiSvgSourcePath = "";
        _aiSvgText = "";
        _aiSvgSummary = "";
        _aiSvgDetailRetryDone = false;
        await LoadSourceAsync(_sourcePath, markDirty: true, forceAi: true);
    }

    private void GeometryPromptBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (GeometryPromptPlaceholder != null)
            GeometryPromptPlaceholder.Visibility = string.IsNullOrEmpty(GeometryPromptBox.Text)
                ? Visibility.Visible
                : Visibility.Collapsed;
    }

    private void UpdateGeometryPromptUi()
    {
        if (GeometryPromptButtonText == null) return;
        bool hasGeometry = _shape != null && !string.IsNullOrWhiteSpace(_aiSvgText);
        GeometryPromptButtonText.Text = hasGeometry ? "Modificar geometría con prompt" : "Crear cortador con prompt";
    }

    private async void GenerateFromPrompt_Click(object sender, RoutedEventArgs e)
    {
        string prompt = GeometryPromptBox.Text.Trim();
        if (prompt.Length == 0)
        {
            ShowBanner("Escribe una descripción o los cambios que quieres aplicar en el cuadro de prompt.", true);
            GeometryPromptBox.Focus();
            return;
        }

        string? sourcePath = (_sourceKind is SourceKind.Image or SourceKind.Model3D) &&
                             File.Exists(_sourcePath)
            ? _sourcePath
            : null;
        string? currentSvg = _shape != null && !string.IsNullOrWhiteSpace(_aiSvgText)
            ? _aiSvgText
            : null;
        SourceKind targetKind = sourcePath is null
            ? SourceKind.Prompt
            : _sourceKind;
        string targetPath = sourcePath ?? "";
        var cfg = _config.Clone();
        var settings = AiSettingsStore.Load();

        int version = ++_loadVersion;
        ++_buildVersion;
        _buildTimer.Stop();
        _aiGeomCts?.Cancel();
        _aiGeomCts?.Dispose();
        _aiGeomCts = new CancellationTokenSource();
        SetBusy(true);
        ResetBannerDismiss();

        try
        {
            var generated = await AiCutterGeometry.GenerateSvgAsync(
                sourcePath, cfg, prompt, settings, null, null, _aiGeomCts.Token,
                AiCutterGeometry.DefaultTimeoutSeconds, currentSvg: currentSvg);
            if (version != _loadVersion) return;

            string svg = generated.Svg;
            string summary = generated.AgentText;
            string description = sourcePath is null
                ? "Diseño por prompt · geometría IA (SVG)"
                : Path.GetFileName(sourcePath) + " · geometría IA (SVG)";
            var shape = AiSvgShapeExtractor.Extract(svg, cfg, description, summary);

            if (shape.DetailLines.Count == 0 && cfg.StampEnabled && cfg.DetailMode != DetailMode.None)
            {
                try
                {
                    var retry = await AiCutterGeometry.GenerateSvgAsync(
                        sourcePath, cfg,
                        "REVISIÓN DEL SELLO: añade al SVG actual unos pocos rasgos interiores reconocibles como líneas abiertas, claras y suficientemente separados para imprimirse. Respeta la silueta y el prompt original; no inventes detalles que contradigan la fuente.",
                        settings, null, null, _aiGeomCts.Token,
                        AiCutterGeometry.DefaultTimeoutSeconds, currentSvg: svg);
                    if (version != _loadVersion) return;
                    var retryShape = AiSvgShapeExtractor.Extract(retry.Svg, cfg, description, retry.AgentText);
                    if (retryShape.DetailLines.Count > 0)
                    {
                        svg = retry.Svg;
                        summary = retry.AgentText;
                        shape = retryShape;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    // Keep the first valid design if the optional stamp-detail correction fails.
                    ShowToast("Se conservó el diseño; la IA no pudo añadir detalles de sello en el reintento.", "", false);
                }
            }

            if (version != _loadVersion) return;
            BuildResult? built = null;
            string? buildError = null;
            await Task.Run(() =>
            {
                try { built = CutterBuilder.Build(shape, cfg); }
                catch (Exception ex) { buildError = ex.Message; }
            });
            if (version != _loadVersion) return;
            if (built is null)
                throw new CutterBuildException(buildError ?? "No se pudo construir la malla desde la geometría generada.");

            _aiSvgSourcePath = sourcePath ?? "";
            _aiSvgText = svg;
            _aiSvgSummary = summary;
            _aiSvgDetailRetryDone = true;
            _sourceKind = targetKind;
            _sourcePath = targetPath;
            _shape = shape;
            _result = built;
            _lastBuildError = null;
            ProjectNameText.Text = sourcePath is null
                ? "Diseño por prompt"
                : Path.GetFileNameWithoutExtension(sourcePath);
            UpdateSourceUi();
            UpdateOptionAvailability();
            ContourPreviewControl.SetData(_shape, _config);
            ApplyResultToUi(built, fitView: true);
            UpdateAiContextCard();
            MarkDirty();
            GeometryPromptBox.Clear();
            ShowToast("Diseño generado. Puedes seguir modificándolo con otro prompt o ajustar los parámetros.", "", true);
        }
        catch (OperationCanceledException)
        {
            if (version == _loadVersion) ShowBanner("Generación con IA cancelada.", true);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion) ShowBanner("No se pudo generar el cortador con el prompt: " + ex.Message, true);
        }
        finally
        {
            if (version == _loadVersion) SetBusy(false);
        }
    }

    private async Task<bool> ApplyStoredGeometryAsync(
        string svg,
        string summary,
        SourceKind kind,
        string sourcePath,
        bool markDirty)
    {
        try
        {
            var cfg = _config.Clone();
            string description = kind == SourceKind.Prompt
                ? "Diseño por prompt · geometría IA (SVG)"
                : Path.GetFileName(sourcePath) + " · geometría IA (SVG)";
            var shape = AiSvgShapeExtractor.Extract(svg, cfg, description, summary);
            BuildResult? built = null;
            string? error = null;
            await Task.Run(() =>
            {
                try { built = CutterBuilder.Build(shape, cfg); }
                catch (Exception ex) { error = ex.Message; }
            });
            if (built is null)
                throw new CutterBuildException(error ?? "No se pudo reconstruir el cortador guardado.");

            _sourceKind = kind;
            _sourcePath = sourcePath;
            _aiSvgSourcePath = kind == SourceKind.Prompt ? "" : sourcePath;
            _aiSvgText = svg;
            _aiSvgSummary = summary;
            _aiSvgDetailRetryDone = true;
            _shape = shape;
            _result = built;
            _lastBuildError = null;
            UpdateSourceUi();
            UpdateOptionAvailability();
            ContourPreviewControl.SetData(_shape, _config);
            ApplyResultToUi(built, fitView: true);
            UpdateAiContextCard();
            if (markDirty) MarkDirty();
            return true;
        }
        catch (Exception ex)
        {
            ShowBanner("No se pudo cargar la geometría SVG del proyecto: " + ex.Message, true);
            return false;
        }
    }

    private void ClearSource_Click(object sender, RoutedEventArgs e)
    {
        _loadVersion++;
        _buildVersion++;
        _buildTimer.Stop();
        _aiGeomCts?.Cancel();
        SetBusy(false);
        _aiSvgSourcePath = "";
        _aiSvgText = "";
        _aiSvgSummary = "";
        _aiSvgDetailRetryDone = false;
        _shape = null;
        _result = null;
        _sourceKind = SourceKind.None;
        _sourcePath = "";
        _lastBuildError = null;
        ForgetBanner();
        UpdateSourceUi();
        UpdateOptionAvailability();
        Viewport3DControl.SetMesh(null, true);
        ContourPreviewControl.SetData(null, _config);
        UpdateStatsUi(null);
        UpdateAiContextCard();
        MarkDirty();
    }

    // ================================================================== presets
    private void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.Tag is string tag) ApplyPreset(tag);
    }

    private void ApplyPreset(string tag)
    {
        if (!CutterPresets.Apply(_config, tag)) return;
        string toastMessage = tag == "stamp"
            ? "Sello activado · pulsa «Ver relieve» para ver el dibujo desde abajo. Se exportará boca abajo para imprimir sin soportes."
            : "Plantilla aplicada. Puedes seguir ajustando cada parámetro.";
        SyncCombosFromConfig();
        ResetBannerDismiss();
        ShowToast(toastMessage, "", true);
    }
}
