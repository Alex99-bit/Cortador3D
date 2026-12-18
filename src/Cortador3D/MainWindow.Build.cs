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
    // ================================================================== source loading
    private async Task LoadSourceAsync(string path, bool markDirty, bool forceAi = false)
    {
        if (!File.Exists(path))
        {
            ShowBanner($"No se encontró el archivo: {path}", true);
            return;
        }
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool isImage = ImageExtensions.Contains(ext);
        bool isModel = ModelExtensions.Contains(ext);
        if (!isImage && !isModel)
        {
            ShowBanner($"Formato «{ext}» no compatible. Usa una imagen (PNG, JPG, BMP, GIF, TIFF) o un modelo 3D (STL, OBJ, GLB).", true);
            return;
        }
        int version = ++_loadVersion;
        _buildTimer.Stop();
        _lastBuildError = null;
        ResetBannerDismiss();
        EmptyOverlay.Visibility = Visibility.Collapsed;
        SetBusy(true);
        try
        {
            _ai?.ResetConversation();
            string fileName = Path.GetFileName(path);
            string? error = null;
            ShapeData? shape = null;
            var cfgSnap = _config.Clone();

            // Geometry is designed by the connected OpenCode agent (tools + vision) as an SVG.
            // Only SVG parsing and 3D cutter construction/conversion happen locally.
            bool reuseCachedSvg = !forceAi && !string.IsNullOrWhiteSpace(_aiSvgText) &&
                                  string.Equals(_aiSvgSourcePath, path, StringComparison.OrdinalIgnoreCase);
            string? svgText = reuseCachedSvg ? _aiSvgText : null;
            string svgSummary = reuseCachedSvg ? _aiSvgSummary : "";
            if (!reuseCachedSvg)
            {
                _aiGeomCts?.Cancel();
                _aiGeomCts?.Dispose();
                _aiGeomCts = new CancellationTokenSource();
                try
                {
                    var aiResult = await AiCutterGeometry.GenerateSvgAsync(path, cfgSnap, null, AiSettingsStore.Load(), null, null, _aiGeomCts.Token, AiCutterGeometry.DefaultTimeoutSeconds);
                    svgText = aiResult.Svg;
                    svgSummary = aiResult.AgentText;
                    _aiSvgSourcePath = path;
                    _aiSvgText = svgText;
                    _aiSvgSummary = svgSummary;
                    _aiSvgDetailRetryDone = false;
                }
                catch (OperationCanceledException)
                {
                    if (version != _loadVersion) return;
                    error = "Generación con IA cancelada.";
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
            }
            if (version != _loadVersion) return;
            if (error is null && !string.IsNullOrWhiteSpace(svgText))
            {
                try
                {
                    shape = AiSvgShapeExtractor.Extract(svgText!, cfgSnap, fileName + " · geometría IA (SVG)", svgSummary);
                    if (shape.DetailLines.Count == 0 && cfgSnap.StampEnabled && cfgSnap.DetailMode != DetailMode.None && !_aiSvgDetailRetryDone)
                    {
                        _aiSvgDetailRetryDone = true;
                        try
                        {
                            var retry = await AiCutterGeometry.GenerateSvgAsync(path, cfgSnap,
                                AiCutterGeometry.StampDetailRetryPrompt,
                                AiSettingsStore.Load(), null, null, _aiGeomCts?.Token ?? CancellationToken.None, AiCutterGeometry.DefaultTimeoutSeconds,
                                currentSvg: svgText);
                            var retryShape = AiSvgShapeExtractor.Extract(retry.Svg, cfgSnap, fileName + " · geometría IA (SVG)", retry.AgentText);
                            if (retryShape.DetailLines.Count > 0)
                            {
                                svgText = retry.Svg;
                                svgSummary = retry.AgentText;
                                shape = retryShape;
                                _aiSvgText = svgText;
                                _aiSvgSummary = svgSummary;
                            }
                        }
                        catch (Exception ex)
                        {
                            if (version != _loadVersion) return;
                            shape.Diagnostics.Add("Se conservó la geometría original; no se pudo completar el reintento de detalles del sello: " + ex.Message);
                        }
                    }
                }
                catch (OperationCanceledException) { if (version != _loadVersion) return; }
                catch (Exception ex)
                {
                    error = ex.Message;
                    _aiSvgSourcePath = "";
                    _aiSvgText = "";
                    _aiSvgSummary = "";
                }
            }
            if (version != _loadVersion) return;
            if (shape is null)
            {
                _shape = null;
                _result = null;
                _sourceKind = SourceKind.None;
                _sourcePath = "";
                UpdateSourceUi();
                UpdateOptionAvailability();
                UpdateStatsUi(null);
                Viewport3DControl.SetMesh(null, true);
                ContourPreviewControl.SetData(null, _config);
                UpdateAiContextCard();
                ShowBanner(error ?? "No se pudo procesar el archivo.", true);
                return;
            }
            _shape = shape;
            _sourceKind = isImage ? SourceKind.Image : SourceKind.Model3D;
            _sourcePath = path;
            if (string.IsNullOrEmpty(_projectPath)) ProjectNameText.Text = Path.GetFileNameWithoutExtension(path);
            UpdateSourceUi();
            UpdateOptionAvailability();
            ContourPreviewControl.SetData(_shape, _config);
            BuildResult? built = null;
            string? buildError = null;
            var buildCfg = _config.Clone();
            await Task.Run(() =>
            {
                try { built = CutterBuilder.Build(shape, buildCfg); }
                catch (Exception ex) { buildError = ex.Message; }
            });
            if (version != _loadVersion) return;
            if (built != null)
            {
                _result = built;
                _lastBuildError = null;
                ApplyResultToUi(built, fitView: true);
            }
            else
            {
                _result = null;
                _lastBuildError = buildError;
                Viewport3DControl.SetMesh(null, true);
                UpdateStatsUi(null);
                ShowBanner(buildError ?? "No se pudo generar el cortador con los parámetros actuales.", true);
                UpdateAiContextCard();
            }
            if (markDirty) MarkDirty();
            if (shape.Diagnostics.Count > 0 && built != null)
                _ = ShowTransientToastLater($"Fuente procesada con {shape.Diagnostics.Count} aviso(s).", null);
        }
        catch (Exception ex)
        {
            ShowBanner($"Error inesperado al cargar la fuente: {ex.Message}", true);
        }
        finally
        {
            if (version == _loadVersion) SetBusy(false);
        }
    }

    private async Task ShowTransientToastLater(string message, string? path)
    {
        await Task.Delay(50);
        if (MessageBanner.Visibility != Visibility.Visible) ShowToast(message, path ?? "", true);
    }

    private void MarkDirty()
    {
        if (_loadingProject) return;
        _dirty = true;
        DirtyDot.Visibility = Visibility.Visible;
    }

    private void ResetBannerDismiss() => _bannerDismissed = false;

    private void SetBusy(bool busy)
    {
        _showBusyRequested = busy;
        BusyOverlay.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (GeometryPromptButton != null) GeometryPromptButton.IsEnabled = !busy;
        if (RegenerateAiButton != null) RegenerateAiButton.IsEnabled = !busy;
        if (ConfigTabs != null) ConfigTabs.IsEnabled = !busy;
        if (PresetPanel != null) PresetPanel.IsEnabled = !busy;
        if (LoadedSourcePanel != null) LoadedSourcePanel.IsEnabled = !busy;
        if (EmptySourcePanel != null) EmptySourcePanel.IsEnabled = !busy;
    }

    private void ScheduleBuild()
    {
        if (_shape == null) return;
        _buildTimer.Stop();
        _buildTimer.Start();
    }

    private async Task BuildNowAsync()
    {
        if (_shape == null) return;
        bool promptOnly = _sourceKind == SourceKind.Prompt;
        if (!promptOnly && (string.IsNullOrEmpty(_sourcePath) || !File.Exists(_sourcePath))) return;
        int version = ++_buildVersion;
        var cfg = _config.Clone();
        string path = _sourcePath;
        string fileName = promptOnly ? "Diseño por prompt" : Path.GetFileName(path);
        ShapeData? newShape = null;
        BuildResult? built = null;
        string? error = null;

        // Re-parse the AI-designed SVG with the current configuration. If no SVG is cached yet
        // (e.g. a project was reopened), ask the connected AI agent to design it once.
        string? svgText = _aiSvgText;
        string svgSummary = _aiSvgSummary;
        if (string.IsNullOrWhiteSpace(svgText) ||
            (!promptOnly && !string.Equals(_aiSvgSourcePath, path, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                var aiResult = await AiCutterGeometry.GenerateSvgAsync(path, cfg, null, AiSettingsStore.Load(), null, null, CancellationToken.None, AiCutterGeometry.DefaultTimeoutSeconds);
                svgText = aiResult.Svg;
                svgSummary = aiResult.AgentText;
                _aiSvgSourcePath = path;
                _aiSvgText = svgText;
                _aiSvgSummary = svgSummary;
            }
            catch (Exception ex) { error = ex.Message; }
            if (version != _buildVersion) return;
        }
        if (error is null && !string.IsNullOrWhiteSpace(svgText))
        {
            try
            {
                newShape = AiSvgShapeExtractor.Extract(svgText!, cfg, fileName + " · geometría IA (SVG)", svgSummary);
                if (newShape.DetailLines.Count == 0 && cfg.StampEnabled && cfg.DetailMode != DetailMode.None &&
                    !_aiSvgDetailRetryDone && !promptOnly)
                {
                    _aiSvgDetailRetryDone = true;
                    try
                    {
                        var retry = await AiCutterGeometry.GenerateSvgAsync(path, cfg,
                            AiCutterGeometry.StampDetailRetryPrompt,
                            AiSettingsStore.Load(), null, null, CancellationToken.None, AiCutterGeometry.DefaultTimeoutSeconds,
                            currentSvg: svgText);
                        var retryShape = AiSvgShapeExtractor.Extract(retry.Svg, cfg, fileName + " · geometría IA (SVG)", retry.AgentText);
                        if (retryShape.DetailLines.Count > 0)
                        {
                            svgText = retry.Svg;
                            svgSummary = retry.AgentText;
                            _aiSvgText = svgText;
                            _aiSvgSummary = svgSummary;
                            newShape = retryShape;
                            if (version != _buildVersion) return;
                        }
                    }
                    catch (Exception ex)
                    {
                        if (version != _buildVersion) return;
                        newShape.Diagnostics.Add("Se conservó la geometría actual; no se pudo completar el reintento de detalles del sello: " + ex.Message);
                    }
                }
            }
            catch (Exception ex) { error = ex.Message; }
        }
        if (newShape != null && error is null)
        {
            await Task.Run(() =>
            {
                try { built = CutterBuilder.Build(newShape, cfg); }
                catch (Exception ex) { error = ex.Message; }
            });
        }
        if (version != _buildVersion) return;
        if (newShape != null)
        {
            _shape = newShape;
            ContourPreviewControl.SetData(_shape, _config);
            UpdateSourceUi();
        }
        if (built != null)
        {
            _result = built;
            _lastBuildError = null;
            ApplyResultToUi(built, fitView: false);
        }
        else
        {
            _lastBuildError = error;
            ShowBanner(error ?? "No se pudo generar el cortador con estos parámetros. Se muestra la última versión válida.", true);
            UpdateAiContextCard();
        }
    }

    private void ApplyResultToUi(BuildResult result, bool fitView)
    {
        Viewport3DControl.SetMesh(result.Mesh, fitView);
        ContourPreviewControl.SetData(_shape, _config);
        UpdateStatsUi(result);
        SetExportEnabled(true);
        if (!result.Validation.IsValid)
        {
            ShowBanner("La malla no supera la validación de estanqueidad. Revisa los parámetros o prueba otra figura.", true);
            UpdateAiContextCard();
            return;
        }
        if (result.Diagnostics.Count > 0)
        {
            if (!_bannerDismissed)
            {
                string text = result.Diagnostics[0];
                if (result.Diagnostics.Count > 1) text += $"  (+{result.Diagnostics.Count - 1} aviso{(result.Diagnostics.Count > 2 ? "s" : "")} más)";
                ShowBanner(text, false);
            }
        }
        else
        {
            ForgetBanner();
        }
        UpdateAiContextCard();
    }

    private void SetExportEnabled(bool enabled)
    {
        ExportStlButton.IsEnabled = enabled;
        Export3mfButton.IsEnabled = enabled;
        ExportObjButton.IsEnabled = enabled;
    }

    private void UpdateStatsUi(BuildResult? result)
    {
        if (result is null)
        {
            SizeChipText.Text = "— × — × — mm";
            TriChipText.Text = "0 triángulos";
            VolumeChipText.Text = "0,0 cm³";
            WatertightText.Text = "Sin malla";
            WatertightDot.Fill = new SolidColorBrush(Color.FromRgb(0x70, 0x73, 0x7C));
            ExportStlButton.IsEnabled = Export3mfButton.IsEnabled = ExportObjButton.IsEnabled = false;
            LegendPlateDot.Visibility = LegendPlateText.Visibility = Visibility.Collapsed;
            LegendDetailDot.Visibility = LegendDetailText.Visibility = Visibility.Collapsed;
            LegendHandleDot.Visibility = LegendHandleText.Visibility = Visibility.Collapsed;
            ViewReliefButton.Visibility = Visibility.Collapsed;
            return;
        }
        var s = result.Stats;
        SizeChipText.Text = $"{s.WidthMm:0.#} × {s.DepthMm:0.#} × {s.HeightMm:0.#} mm";
        TriChipText.Text = $"{s.TriangleCount:N0} triángulos";
        VolumeChipText.Text = $"{s.VolumeCm3:0.0} cm³ · ≈ {s.ApproxWeightGrams:0} g PLA";
        bool ok = result.Validation.IsValid;
        WatertightText.Text = ok ? "Estanco" : "Revisar malla";
        WatertightDot.Fill = (Brush)FindResource(ok ? "SuccessBrush" : "DangerBrush");
        bool hasPlate = result.Mesh.Triangles.Any(t => t.Region == RegionKind.Plate);
        bool hasDetail = result.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail);
        bool hasHandle = result.Mesh.Triangles.Any(t => t.Region == RegionKind.Handle);
        LegendPlateDot.Visibility = LegendPlateText.Visibility = hasPlate ? Visibility.Visible : Visibility.Collapsed;
        LegendDetailDot.Visibility = LegendDetailText.Visibility = hasDetail ? Visibility.Visible : Visibility.Collapsed;
        LegendHandleDot.Visibility = LegendHandleText.Visibility = Visibility.Collapsed;
        LegendHandleDot.Visibility = LegendHandleText.Visibility = hasHandle ? Visibility.Visible : Visibility.Collapsed;
        ViewReliefButton.Visibility = hasDetail && ViewTabs.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSourceUi()
    {
        bool hasSource = _shape != null && _sourceKind != SourceKind.None;
        EmptySourcePanel.Visibility = hasSource ? Visibility.Collapsed : Visibility.Visible;
        LoadedSourcePanel.Visibility = hasSource ? Visibility.Visible : Visibility.Collapsed;
        EmptyOverlay.Visibility = hasSource ? Visibility.Collapsed : Visibility.Visible;
        UpdateContourStatsUi();
        if (!hasSource)
        {
            SourceBadge.Text = "SIN ARCHIVO";
            SourceNameText.Text = "";
            SourceThumbnail.Source = null;
            ViewLegend.Visibility = Visibility.Collapsed;
            UpdateGeometryPromptUi();
            return;
        }
        ViewLegend.Visibility = Visibility.Visible;
        if (_sourceKind == SourceKind.Prompt)
        {
            SourceBadge.Text = "PROMPT";
            SourceNameText.Text = "Diseño por prompt";
            SourceTypeText.Text = "Geometría creada o editada con IA";
            SourceInfoText.Text = _shape != null ? $"Figura {_shape.WidthMm:0.#} × {_shape.HeightMm:0.#} mm" : "";
            SourceThumbnail.Source = null;
            SourceModelIcon.Visibility = Visibility.Collapsed;
            ChangeSourceButton.Visibility = Visibility.Collapsed;
            RegenerateAiButton.Visibility = Visibility.Collapsed;
            UpdateGeometryPromptUi();
            return;
        }
        SourceBadge.Text = _sourceKind == SourceKind.Image ? "IMAGEN" : "MODELO 3D";
        SourceNameText.Text = Path.GetFileName(_sourcePath);
        ChangeSourceButton.Visibility = Visibility.Visible;
        RegenerateAiButton.Visibility = Visibility.Visible;
        if (_sourceKind == SourceKind.Image)
        {
            SourceTypeText.Text = "Imagen · geometría diseñada por IA";
            SourceThumbnail.Source = LoadThumbnail(_sourcePath);
            SourceModelIcon.Visibility = Visibility.Collapsed;
            ChangeSourceText.Text = "Cambiar imagen";
            ChangeSourceIcon.Data = (Geometry)FindResource("IconImage");
        }
        else
        {
            SourceTypeText.Text = $"Modelo {Path.GetExtension(_sourcePath).TrimStart('.').ToUpperInvariant()} · geometría diseñada por IA";
            SourceThumbnail.Source = null;
            SourceModelIcon.Visibility = Visibility.Visible;
            ChangeSourceText.Text = "Cambiar modelo 3D";
            ChangeSourceIcon.Data = (Geometry)FindResource("IconCube");
        }
        SourceInfoText.Text = _shape != null ? $"Figura {_shape.WidthMm:0.#} × {_shape.HeightMm:0.#} mm" : "";
        UpdateGeometryPromptUi();
    }

    private void UpdateContourStatsUi()
    {
        if (ContourStatsText == null) return;
        if (_shape == null)
        {
            ContourStatsText.Text = "Sin contorno";
            return;
        }
        int vertices = _shape.Loops.Sum(l => l.Points.Count);
        int outers = _shape.Loops.Count(l => !l.IsHole);
        string mode = _config.AutoContourDetail
            ? $"auto · error ≤ {_config.SimplifyToleranceMm:0.###} mm"
            : $"manual · máx. {(int)_config.ContourMaxVertices} vért./contorno";
        ContourStatsText.Text = $"{outers} contorno(s) · {vertices:N0} vértices · {_shape.DetailLines.Count} trazo(s) de relieve · {mode}";
    }

    private static ImageSource? LoadThumbnail(string path)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bmp.DecodePixelWidth = 160;
            bmp.UriSource = new Uri(path, UriKind.Absolute);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }
}
