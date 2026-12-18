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

public enum SourceKind { None, Image, Model3D, Prompt }

public partial class MainWindow : Window
{
    private static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" };
    private static readonly string[] ModelExtensions = ModelShapeExtractor.SupportedExtensions;
    private static readonly string[] ExampleFiles = { "estrella.png", "galleta.png", "corazon.png", "modelo_estrella.stl" };

    private readonly CutterConfig _config = new();
    private readonly DispatcherTimer _buildTimer;
    private readonly DispatcherTimer _toastTimer;
    private ShapeData? _shape;
    private BuildResult? _result;
    private SourceKind _sourceKind = SourceKind.None;
    private string _sourcePath = "";
    private string _projectPath = "";
    private string _toastActionTarget = "";
    private bool _dirty;
    private bool _loadingProject;
    private bool _syncingCombos;
    private bool _showBusyRequested;
    private bool _initialized;
    private bool _forceClose;
    private int _buildVersion;
    private int _loadVersion;
    private int _exampleIndex;
    private string? _lastBuildError;
    private bool _bannerDismissed;
    private readonly object _bitmapCacheLock = new();
    private string _bitmapCachePath = "";
    private BitmapData? _bitmapCache;
    private string _aiSvgSourcePath = "";
    private string _aiSvgText = "";
    private string _aiSvgSummary = "";
    private bool _aiSvgDetailRetryDone;
    private CancellationTokenSource? _aiGeomCts;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _config;
        _buildTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(240) };
        _buildTimer.Tick += async (_, _) => { _buildTimer.Stop(); await BuildNowAsync(); };
        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(7) };
        _toastTimer.Tick += (_, _) => HideToast();

        PopulateCombos();
        SyncCombosFromConfig();
        _config.PropertyChanged += Config_PropertyChanged;
        _config.AppliedFromAi += (_, _) => { SyncCombosFromConfig(); UpdateOptionAvailability(); ResetBannerDismiss(); };
        ProfilePreviewControl.SetConfig(_config);
        UpdateOptionAvailability();
        UpdateSourceUi();
        UpdateStatsUi(null);
        UpdateAiContextCard();
        InitializeAi();

        Loaded += MainWindow_Loaded;
        _initialized = true;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateAiStatusUi();
        var args = Environment.GetCommandLineArgs();
        string? preset = null, file = null, screenshot = null, aiSend = null, tabName = null;
        int delay = 2400;
        bool view2d = false, openAiSettings = false, aiApply = false, viewBottom = false;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--preset" && i + 1 < args.Length) preset = args[++i];
            else if (args[i] == "--sample" && i + 1 < args.Length) file = ResolveSamplePath(args[++i]);
            else if (args[i] == "--screenshot" && i + 1 < args.Length) screenshot = args[++i];
            else if (args[i] == "--delay" && i + 1 < args.Length && int.TryParse(args[++i], out int d)) delay = d;
            else if (args[i] == "--view" && i + 1 < args.Length) view2d = string.Equals(args[++i], "2d", StringComparison.OrdinalIgnoreCase);
            else if (args[i] == "--ai-settings") openAiSettings = true;
            else if (args[i] == "--ai-send" && i + 1 < args.Length) aiSend = args[++i];
            else if (args[i] == "--ai-apply") aiApply = true;
            else if (args[i] == "--view-bottom") viewBottom = true;
            else if (args[i] == "--tab" && i + 1 < args.Length) tabName = args[++i].ToLowerInvariant();
            else if (!args[i].StartsWith("--") && File.Exists(args[i])) file = args[i];
        }
        if (!string.IsNullOrEmpty(file))
        {
            await LoadSourceAsync(file, markDirty: false);
            if (!string.IsNullOrEmpty(preset)) ApplyPreset(preset);
        }
        if (view2d)
        {
            ViewTabs.SelectedIndex = 1;
        }
        if (!string.IsNullOrEmpty(tabName))
        {
            ConfigTabs.SelectedIndex = tabName switch { "perfil" or "profile" => 1, "sello" or "stamp" => 2, "asa" or "handle" => 3, _ => 0 };
        }
        if (!string.IsNullOrEmpty(aiSend))
        {
            await WaitForAiReadyAsync(16000);
            var reply = await SendAiAsync(aiSend);
            if (aiApply && reply?.Patch is { Count: > 0 })
            {
                _config.ApplyPartial(reply.Patch);
                ClampConfigToUiRanges();
            }
        }
        if (openAiSettings) OpenAiSettings_Click(this, new RoutedEventArgs());
        if (!string.IsNullOrEmpty(screenshot))
        {
            await Task.Delay(Math.Max(300, delay - (viewBottom ? 500 : 0)));
            if (viewBottom)
            {
                ViewTabs.SelectedIndex = 0;
                Viewport3DControl.ViewFromBelow();
                await Task.Delay(500);
            }
            CaptureWindowToPng(screenshot);
            _forceClose = true;
            Close();
        }
        else if (viewBottom)
        {
            Viewport3DControl.ViewFromBelow();
        }
    }

    private string ResolveSamplePath(string name)
    {
        if (Path.IsPathRooted(name) && File.Exists(name)) return name;
        string dir = Path.Combine(AppContext.BaseDirectory, "Assets", "Samples");
        return Path.Combine(dir, name);
    }

    // ================================================================== combos / config sync
    private void PopulateCombos()
    {
        BackgroundModeCombo.ItemsSource = new[] { BackgroundMode.Auto, BackgroundMode.DarkOnLight, BackgroundMode.LightOnDark, BackgroundMode.Alpha, BackgroundMode.CornerColor }
            .Select(v => new OptionItem<BackgroundMode>(v, v.ToDisplay())).ToList();
        ProjectionAxisCombo.ItemsSource = Enum.GetValues<ProjectionAxis>().Select(v => new OptionItem<ProjectionAxis>(v, v.ToDisplay())).ToList();
        EdgeStyleCombo.ItemsSource = Enum.GetValues<EdgeStyle>().Select(v => new OptionItem<EdgeStyle>(v, v.ToDisplay())).ToList();
        FlangePositionCombo.ItemsSource = Enum.GetValues<FlangePosition>().Select(v => new OptionItem<FlangePosition>(v, v.ToDisplay())).ToList();
        DetailModeCombo.ItemsSource = new[] { DetailMode.Auto, DetailMode.DarkLines, DetailMode.EdgesSobel, DetailMode.None }
            .Select(v => new OptionItem<DetailMode>(v, v.ToDisplay())).ToList();
        HandleTypeCombo.ItemsSource = Enum.GetValues<HandleType>().Select(v => new OptionItem<HandleType>(v, v.ToDisplay())).ToList();
    }

    private void SyncCombosFromConfig()
    {
        _syncingCombos = true;
        try
        {
            SelectCombo(BackgroundModeCombo, _config.BackgroundMode);
            SelectCombo(ProjectionAxisCombo, _config.ProjectionAxis);
            SelectCombo(EdgeStyleCombo, _config.EdgeStyle);
            SelectCombo(FlangePositionCombo, _config.FlangePosition);
            SelectCombo(DetailModeCombo, _config.DetailMode);
            SelectCombo(HandleTypeCombo, _config.HandleType);
        }
        finally { _syncingCombos = false; }
    }

    private static void SelectCombo<T>(ComboBox combo, T value) where T : struct, Enum
    {
        if (combo.ItemsSource is not IEnumerable<OptionItem<T>> items) return;
        int i = 0;
        foreach (var item in items)
        {
            if (EqualityComparer<T>.Default.Equals(item.Value, value)) { combo.SelectedIndex = i; return; }
            i++;
        }
    }

    private void OptionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingCombos || !_initialized) return;
        _syncingCombos = true;
        try
        {
            if (sender == BackgroundModeCombo && BackgroundModeCombo.SelectedItem is OptionItem<BackgroundMode> bm)
            {
                var old = _config.BackgroundMode;
                _config.BackgroundMode = bm.Value;
                // Transparent PNGs usually need to preserve inner holes (donuts, letters); Otsu images usually need them filled.
                if (old != bm.Value)
                {
                    if (bm.Value == BackgroundMode.Alpha && _config.FillHoles) _config.FillHoles = false;
                    else if (old == BackgroundMode.Alpha && bm.Value != BackgroundMode.Alpha && !_config.FillHoles) _config.FillHoles = true;
                }
            }
            else if (sender == ProjectionAxisCombo && ProjectionAxisCombo.SelectedItem is OptionItem<ProjectionAxis> pa) _config.ProjectionAxis = pa.Value;
            else if (sender == EdgeStyleCombo && EdgeStyleCombo.SelectedItem is OptionItem<EdgeStyle> es) _config.EdgeStyle = es.Value;
            else if (sender == FlangePositionCombo && FlangePositionCombo.SelectedItem is OptionItem<FlangePosition> fp) _config.FlangePosition = fp.Value;
            else if (sender == DetailModeCombo && DetailModeCombo.SelectedItem is OptionItem<DetailMode> dm) _config.DetailMode = dm.Value;
            else if (sender == HandleTypeCombo && HandleTypeCombo.SelectedItem is OptionItem<HandleType> ht) _config.HandleType = ht.Value;
        }
        finally { _syncingCombos = false; }
    }

    private void Config_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_initialized) return;
        SyncCombosFromConfig();
        UpdateOptionAvailability();
        UpdateContourStatsUi();
        ProfilePreviewControl.SetConfig(_config);
        if (_shape != null) ContourPreviewControl.SetData(_shape, _config);
        UpdateAiContextCard();
        if (!_loadingProject)
        {
            MarkDirty();
            ResetBannerDismiss();
            ScheduleBuild();
        }
    }

    private void UpdateOptionAvailability()
    {
        if (ThresholdField == null) return;
        ThresholdField.IsEnabled = !_config.AutoThreshold;
        ContourToleranceField.IsEnabled = _config.AutoContourDetail;
        ContourMaxVerticesField.IsEnabled = !_config.AutoContourDetail;
        bool hasBevel = _config.EdgeStyle != EdgeStyle.Straight;
        EdgeBevelWidthField.IsEnabled = hasBevel;
        EdgeBevelHeightField.IsEnabled = hasBevel;
        FlangeParamsPanel.IsEnabled = _config.FlangeEnabled;
        StampEnabledPanel.IsEnabled = _config.StampEnabled;
        StampDetailPanel.IsEnabled = _config.StampEnabled && _config.DetailMode != DetailMode.None;
        HandleParamsPanel.IsEnabled = _config.HandleType != HandleType.None;
        // AI-first generation: local image-reading / projection option cards are kept only for compatibility.
        ImageOptionsCard.Visibility = Visibility.Collapsed;
        ModelOptionsCard.Visibility = Visibility.Collapsed;
    }

    // ================================================================== source loading
    private BitmapData LoadBitmapCached(string path)
    {
        lock (_bitmapCacheLock)
        {
            if (_bitmapCache != null && string.Equals(_bitmapCachePath, path, StringComparison.OrdinalIgnoreCase))
                return _bitmapCache;
            var bmp = ImageShapeExtractor.LoadBitmap(path);
            _bitmapCachePath = path;
            _bitmapCache = bmp;
            return bmp;
        }
    }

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
                                "REVISIÓN: faltan detalles interiores claramente distinguibles en la fuente. Añade solo los rasgos que realmente se vean; no inventes ni completes partes ambiguas. Manténlos dentro de la silueta y fuera de los huecos.",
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
                            "REVISIÓN: faltan detalles interiores claramente distinguibles en la fuente. Añade solo los rasgos que realmente se vean; no inventes ni completes partes ambiguas. Manténlos dentro de la silueta y fuera de los huecos.",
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

    // ================================================================== export / project
    private string DefaultExportBaseName()
    {
        string baseName = _sourceKind == SourceKind.Prompt
            ? "cortador_prompt"
            : string.IsNullOrEmpty(_sourcePath)
                ? "cortador"
                : Path.GetFileNameWithoutExtension(_sourcePath);
        foreach (char c in Path.GetInvalidFileNameChars()) baseName = baseName.Replace(c, '_');
        return baseName + "_cortador";
    }

    private void ExportStl_Click(object sender, RoutedEventArgs e) => ExportWithDialog("stl");
    private void Export3Mf_Click(object sender, RoutedEventArgs e) => ExportWithDialog("3mf");
    private void ExportObj_Click(object sender, RoutedEventArgs e) => ExportWithDialog("obj");

    /// <summary>Stamp cutters with relief ridges are rotated upside-down on export so the ridges print upwards
    /// from the plate (support-free). Cutters with a handle keep the normal orientation because the handle
    /// would end up on the build plate.</summary>
    private bool ShouldFlipStampForExport()
    {
        if (_result is null || !_config.StampEnabled || !_config.StampExportUpsideDown) return false;
        if (_config.HandleType != HandleType.None) return false;
        return _result.Mesh.Triangles.Any(t => t.Region == RegionKind.Detail);
    }

    private void ExportWithDialog(string format)
    {
        if (_result is null || _result.Mesh.Triangles.Count == 0)
        {
            ShowBanner("Todavía no hay ninguna malla para exportar. Importa una fuente o crea el cortador con un prompt.", true);
            return;
        }
        if (_lastBuildError != null)
        {
            ShowBanner("Los parámetros actuales tienen un error; corrige el aviso antes de exportar.", true);
            return;
        }
        if (!_result.Validation.IsValid)
        {
            ShowBanner("La malla no es estanca; no se exportó el archivo. Ajusta los parámetros.", true);
            return;
        }
        string ext = format.ToLowerInvariant();
        string filter = format switch
        {
            "stl" => "Malla STL binaria (*.stl)|*.stl",
            "3mf" => "Proyecto 3D Manufacturing (*.3mf)|*.3mf",
            _ => "Wavefront OBJ (*.obj)|*.obj"
        };
        bool flip = ShouldFlipStampForExport();
        string suggestedName = DefaultExportBaseName() + (flip ? "_boca_abajo" : "") + "." + ext;
        var dlg = new SaveFileDialog
        {
            Title = $"Exportar {format.ToUpperInvariant()}{(flip ? " (boca abajo para imprimir)" : "")}",
            Filter = filter,
            DefaultExt = "." + ext,
            AddExtension = true,
            FileName = suggestedName,
            InitialDirectory = AppPaths.ExportsDir,
            OverwritePrompt = true
        };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            string path = dlg.FileName;
            var exportMesh = flip ? Exporters.ForUpsideDownPrint(_result.Mesh) : _result.Mesh;
            switch (format)
            {
                case "stl": Exporters.ExportStl(path, exportMesh); break;
                case "3mf": Exporters.Export3Mf(path, exportMesh, Path.GetFileNameWithoutExtension(path)); break;
                default: Exporters.ExportObj(path, exportMesh); break;
            }
            long kb = Math.Max(1, new FileInfo(path).Length / 1024);
            string note = flip ? " · boca abajo para imprimir sin soportes" : "";
            ShowToast($"{format.ToUpperInvariant()} exportado{note} · {_result.Stats.TriangleCount:N0} triángulos · {kb:N0} KB", path, true);
        }
        catch (Exception ex)
        {
            ShowBanner($"No se pudo exportar el archivo: {ex.Message}", true);
        }
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e) => SaveProject(forceDialog: false);

    private bool SaveProject(bool forceDialog)
    {
        string path = _projectPath;
        if (forceDialog || string.IsNullOrEmpty(path))
        {
            var dlg = new SaveFileDialog
            {
                Title = "Guardar proyecto",
                Filter = "Proyecto Cortador3D (*.cortador3d)|*.cortador3d",
                DefaultExt = ProjectStore.Extension,
                AddExtension = true,
                FileName = (string.IsNullOrEmpty(_projectPath)
                    ? (_sourceKind == SourceKind.Prompt
                        ? "cortador_prompt"
                        : string.IsNullOrEmpty(_sourcePath) ? "mi_cortador" : Path.GetFileNameWithoutExtension(_sourcePath))
                    : Path.GetFileNameWithoutExtension(_projectPath)) + ProjectStore.Extension,
                InitialDirectory = AppPaths.DataDir,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            var project = new ProjectFile
            {
                SourceType = _sourceKind switch { SourceKind.Image => "image", SourceKind.Model3D => "model", SourceKind.Prompt => "prompt", _ => "none" },
                SourcePath = _sourcePath,
                Config = _config.Clone(),
                GeometrySvg = _aiSvgText,
                GeometrySummary = _aiSvgSummary
            };
            ProjectStore.Save(path, project);
            _projectPath = path;
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            ProjectNameText.Text = Path.GetFileNameWithoutExtension(path);
            ShowToast("Proyecto guardado", path, true);
            return true;
        }
        catch (Exception ex)
        {
            ShowBanner($"No se pudo guardar el proyecto: {ex.Message}", true);
            return false;
        }
    }

    private async void OpenProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Abrir proyecto",
            Filter = "Proyecto Cortador3D (*.cortador3d)|*.cortador3d|Todos los archivos|*.*",
            CheckFileExists = true,
            InitialDirectory = AppPaths.DataDir
        };
        if (dlg.ShowDialog(this) != true) return;
        await LoadProjectAsync(dlg.FileName);
    }

    private async Task LoadProjectAsync(string path)
    {
        try
        {
            var project = ProjectStore.Load(path);
            _loadingProject = true;
            _loadVersion++;
            _buildVersion++;
            _aiGeomCts?.Cancel();
            SetBusy(false);
            _buildTimer.Stop();
            _config.CopyFrom(project.Config);
            SyncCombosFromConfig();
            _loadingProject = false;
            _projectPath = path;
            ProjectNameText.Text = Path.GetFileNameWithoutExtension(path);
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            _result = null;
            _shape = null;
            _sourceKind = SourceKind.None;
            _sourcePath = "";
            _aiSvgSourcePath = "";
            _aiSvgText = "";
            _aiSvgSummary = "";
            _aiSvgDetailRetryDone = false;
            ForgetBanner();
            UpdateOptionAvailability();
            UpdateSourceUi();
            UpdateStatsUi(null);
            Viewport3DControl.SetMesh(null, true);
            ContourPreviewControl.SetData(null, _config);
            UpdateAiContextCard();
            if (string.Equals(project.SourceType, "prompt", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(project.GeometrySvg))
            {
                await ApplyStoredGeometryAsync(project.GeometrySvg, project.GeometrySummary, SourceKind.Prompt, "", markDirty: false);
            }
            else if (!string.IsNullOrEmpty(project.SourcePath))
            {
                if (File.Exists(project.SourcePath))
                {
                    if (!string.IsNullOrWhiteSpace(project.GeometrySvg))
                    {
                        _aiSvgSourcePath = project.SourcePath;
                        _aiSvgText = project.GeometrySvg;
                        _aiSvgSummary = project.GeometrySummary;
                        _aiSvgDetailRetryDone = true;
                    }
                    await LoadSourceAsync(project.SourcePath, markDirty: false);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(project.GeometrySvg))
                    {
                        await ApplyStoredGeometryAsync(project.GeometrySvg, project.GeometrySummary, SourceKind.Prompt, "", markDirty: false);
                        ShowBanner($"No se encontró la fuente original ({project.SourcePath}), pero se recuperó la geometría SVG guardada. Puedes seguir editándola con prompts.", false);
                    }
                    else
                    {
                        ShowBanner($"El proyecto se cargó, pero no se encontró la fuente original: {project.SourcePath}. Vuelve a importar el archivo; tus parámetros se conservan.", true);
                    }
                }
            }
            _dirty = false;
            DirtyDot.Visibility = Visibility.Collapsed;
            if (_lastBuildError is null) ShowToast("Proyecto abierto", path, true);
        }
        catch (Exception ex)
        {
            _loadingProject = false;
            ShowBanner($"No se pudo abrir el proyecto: {ex.Message}", true);
        }
    }

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (_dirty)
        {
            var res = MessageBox.Show(this, "Hay cambios sin guardar. ¿Quieres guardarlos antes de empezar un proyecto nuevo?", "Cortador3D Studio", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (res == MessageBoxResult.Cancel) return;
            if (res == MessageBoxResult.Yes && !SaveProject(forceDialog: false)) return;
        }
        _loadingProject = true;
        _loadVersion++;
        _buildVersion++;
        _buildTimer.Stop();
        _aiGeomCts?.Cancel();
        SetBusy(false);
        _config.CopyFrom(new CutterConfig());
        SyncCombosFromConfig();
        _loadingProject = false;
        _projectPath = "";
        _projectNameReset();
        DirtyDot.Visibility = Visibility.Collapsed;
        _dirty = false;
        _sourceKind = SourceKind.None; _sourcePath = ""; _shape = null; _result = null; _lastBuildError = null;
        _aiSvgSourcePath = ""; _aiSvgText = ""; _aiSvgSummary = ""; _aiSvgDetailRetryDone = false;
        ForgetBanner();
        UpdateSourceUi();
        UpdateOptionAvailability();
        UpdateStatsUi(null);
        Viewport3DControl.SetMesh(null, true);
        ContourPreviewControl.SetData(null, _config);
        UpdateAiContextCard();
        _exampleIndex = 0;
    }

    private void _projectNameReset() => ProjectNameText.Text = "Proyecto sin título";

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
