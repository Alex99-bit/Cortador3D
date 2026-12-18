using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Cortador3D.Models;

/// <summary>Todas las opciones del cortador. Notifica cambios para la UI y se serializa en el proyecto.</summary>
public sealed partial class CutterConfig : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public CutterConfig()
    {
        TargetWidthMm = 80;
        SmoothingLevel = 2;
        SimplifyToleranceMm = 0.03;
        AutoContourDetail = true;
        ContourMaxVertices = 160;
        PreserveCorners = true;
        MinIslandAreaMm2 = 3.0;
        KeepLargestOnly = false;
        InvertMask = false;
        FillHoles = true;
        BackgroundMode = BackgroundMode.Auto;
        AutoThreshold = true;
        Threshold = 128;
        CleanupRadiusPx = 1;
        ProjectionAxis = ProjectionAxis.Z;
        ModelResolution = 512;
        ModelRotationDeg = 0;
        CutHeightMm = 18;
        WallThicknessMm = 2.0;
        EdgeStyle = EdgeStyle.DoubleBevel;
        EdgeBevelWidthMm = 0.6;
        EdgeBevelHeightMm = 1.5;
        FlangeEnabled = true;
        FlangePosition = FlangePosition.Top;
        FlangeWidthMm = 3.0;
        FlangeThicknessMm = 2.0;
        StampEnabled = false;
        StampRecessMm = 4.5;
        StampPlateThicknessMm = 1.6;
        StampExportUpsideDown = true;
        DetailMode = DetailMode.Auto;
        DetailThreshold = 110;
        DetailHeightMm = 1.2;
        DetailWidthMm = 1.6;
        DetailMarginMm = 1.2;
        DetailSimplifyMm = 0.15;
        HandleType = HandleType.None;
        HandleHeightMm = 14;
        HandleDiameterMm = 7;
        HandleAngleDeg = 0;
        HandleFootLiftMm = 1.0;
    }

    // ---------- Forma ----------
    private double _targetWidthMm;
    public double TargetWidthMm { get => _targetWidthMm; set => Set(ref _targetWidthMm, value); }

    private double _smoothingLevel;
    public double SmoothingLevel { get => _smoothingLevel; set => Set(ref _smoothingLevel, value); }

    private double _simplifyToleranceMm;
    /// <summary>Legacy max-error tolerance kept for project compatibility and AI patches.</summary>
    public double SimplifyToleranceMm { get => _simplifyToleranceMm; set => Set(ref _simplifyToleranceMm, value); }

    private bool _autoContourDetail;
    /// <summary>When true, the contour uses adaptive curvature-based detail. When false, ContourMaxVertices sets the budget.</summary>
    public bool AutoContourDetail { get => _autoContourDetail; set => Set(ref _autoContourDetail, value); }

    private double _contourMaxVertices;
    /// <summary>Manual per-contour vertex budget used when AutoContourDetail is false.</summary>
    public double ContourMaxVertices { get => _contourMaxVertices; set => Set(ref _contourMaxVertices, value); }

    private bool _preserveCorners;
    /// <summary>Protect sharp corners (star tips, letter corners) from smoothing.</summary>
    public bool PreserveCorners { get => _preserveCorners; set => Set(ref _preserveCorners, value); }

    private double _minIslandAreaMm2;
    public double MinIslandAreaMm2 { get => _minIslandAreaMm2; set => Set(ref _minIslandAreaMm2, value); }

    private bool _keepLargestOnly;
    public bool KeepLargestOnly { get => _keepLargestOnly; set => Set(ref _keepLargestOnly, value); }

    private bool _invertMask;
    public bool InvertMask { get => _invertMask; set => Set(ref _invertMask, value); }

    private bool _fillHoles;
    public bool FillHoles { get => _fillHoles; set => Set(ref _fillHoles, value); }

    // ---------- Imagen ----------
    private BackgroundMode _backgroundMode;
    public BackgroundMode BackgroundMode { get => _backgroundMode; set => Set(ref _backgroundMode, value); }

    private bool _autoThreshold;
    public bool AutoThreshold { get => _autoThreshold; set => Set(ref _autoThreshold, value); }

    private double _threshold;
    public double Threshold { get => _threshold; set => Set(ref _threshold, value); }

    private double _cleanupRadiusPx;
    public double CleanupRadiusPx { get => _cleanupRadiusPx; set => Set(ref _cleanupRadiusPx, value); }

    // ---------- Modelo 3D ----------
    private ProjectionAxis _projectionAxis;
    public ProjectionAxis ProjectionAxis { get => _projectionAxis; set => Set(ref _projectionAxis, value); }

    private double _modelResolution;
    public double ModelResolution { get => _modelResolution; set => Set(ref _modelResolution, value); }

    private double _modelRotationDeg;
    public double ModelRotationDeg { get => _modelRotationDeg; set => Set(ref _modelRotationDeg, value); }

    // ---------- Perfil ----------
    private double _cutHeightMm;
    public double CutHeightMm { get => _cutHeightMm; set => Set(ref _cutHeightMm, value); }

    private double _wallThicknessMm;
    public double WallThicknessMm { get => _wallThicknessMm; set => Set(ref _wallThicknessMm, value); }

    private EdgeStyle _edgeStyle;
    public EdgeStyle EdgeStyle { get => _edgeStyle; set => Set(ref _edgeStyle, value); }

    private double _edgeBevelWidthMm;
    public double EdgeBevelWidthMm { get => _edgeBevelWidthMm; set => Set(ref _edgeBevelWidthMm, value); }

    private double _edgeBevelHeightMm;
    public double EdgeBevelHeightMm { get => _edgeBevelHeightMm; set => Set(ref _edgeBevelHeightMm, value); }

    private bool _flangeEnabled;
    public bool FlangeEnabled { get => _flangeEnabled; set => Set(ref _flangeEnabled, value); }

    private FlangePosition _flangePosition;
    public FlangePosition FlangePosition { get => _flangePosition; set => Set(ref _flangePosition, value); }

    private double _flangeWidthMm;
    public double FlangeWidthMm { get => _flangeWidthMm; set => Set(ref _flangeWidthMm, value); }

    private double _flangeThicknessMm;
    public double FlangeThicknessMm { get => _flangeThicknessMm; set => Set(ref _flangeThicknessMm, value); }

    // ---------- Sello ----------
    private bool _stampEnabled;
    public bool StampEnabled { get => _stampEnabled; set => Set(ref _stampEnabled, value); }

    private double _stampRecessMm;
    public double StampRecessMm { get => _stampRecessMm; set => Set(ref _stampRecessMm, value); }

    private double _stampPlateThicknessMm;
    public double StampPlateThicknessMm { get => _stampPlateThicknessMm; set => Set(ref _stampPlateThicknessMm, value); }

    private bool _stampExportUpsideDown;
    /// <summary>When true (and no handle is attached), stamp cutters are rotated 180° around X on export so the
    /// relief ridges print upwards from the plate without supports; the printed cutter is simply flipped for use.</summary>
    public bool StampExportUpsideDown { get => _stampExportUpsideDown; set => Set(ref _stampExportUpsideDown, value); }

    private DetailMode _detailMode;
    public DetailMode DetailMode { get => _detailMode; set => Set(ref _detailMode, value); }

    private double _detailThreshold;
    public double DetailThreshold { get => _detailThreshold; set => Set(ref _detailThreshold, value); }

    private double _detailHeightMm;
    public double DetailHeightMm { get => _detailHeightMm; set => Set(ref _detailHeightMm, value); }

    private double _detailWidthMm;
    public double DetailWidthMm { get => _detailWidthMm; set => Set(ref _detailWidthMm, value); }

    private double _detailMarginMm;
    public double DetailMarginMm { get => _detailMarginMm; set => Set(ref _detailMarginMm, value); }

    private double _detailSimplifyMm;
    public double DetailSimplifyMm { get => _detailSimplifyMm; set => Set(ref _detailSimplifyMm, value); }

    // ---------- Asa ----------
    private HandleType _handleType;
    public HandleType HandleType { get => _handleType; set => Set(ref _handleType, value); }

    private double _handleHeightMm;
    public double HandleHeightMm { get => _handleHeightMm; set => Set(ref _handleHeightMm, value); }

    private double _handleDiameterMm;
    public double HandleDiameterMm { get => _handleDiameterMm; set => Set(ref _handleDiameterMm, value); }

    private double _handleAngleDeg;
    public double HandleAngleDeg { get => _handleAngleDeg; set => Set(ref _handleAngleDeg, value); }

    private double _handleFootLiftMm;
    public double HandleFootLiftMm { get => _handleFootLiftMm; set => Set(ref _handleFootLiftMm, value); }

    /// <summary>Clamps numeric options to the same safe ranges exposed by the desktop UI.</summary>
    public void ClampToUiRanges()
    {
        foreach (var prop in NumericProperties)
        {
            if (CutterOptionRanges.TryGet(prop.Name, out var range))
                prop.SetValue(this, Math.Clamp((double)prop.GetValue(this)!, range.Min, range.Max));
        }
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
