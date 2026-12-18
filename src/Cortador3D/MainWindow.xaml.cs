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
}
