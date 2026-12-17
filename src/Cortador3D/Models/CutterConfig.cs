using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace Cortador3D.Models;

public enum BackgroundMode
{
    [DisplayName("Objeto oscuro sobre fondo claro")] DarkOnLight = 0,
    [DisplayName("Objeto claro sobre fondo oscuro")] LightOnDark = 1,
    [DisplayName("Usar transparencia (canal alfa)")] Alpha = 2,
    [DisplayName("Quitar color de fondo (esquinas)")] CornerColor = 3,
    [DisplayName("Automático (detecta transparencia y fondo)")] Auto = 4
}

public enum EdgeStyle
{
    [DisplayName("Recto (sin bisel)")] Straight = 0,
    [DisplayName("Bisel exterior")] OuterBevel = 1,
    [DisplayName("Bisel interior")] InnerBevel = 2,
    [DisplayName("Doble bisel (filo fino)")] DoubleBevel = 3
}

public enum FlangePosition
{
    [DisplayName("Superior (reborde de agarre)")] Top = 0,
    [DisplayName("Inferior (refuerzo de apoyo)")] Bottom = 1
}

public enum DetailMode
{
    [DisplayName("Líneas oscuras (line art)")] DarkLines = 0,
    [DisplayName("Bordes y relieves (Sobel)")] EdgesSobel = 1,
    [DisplayName("Sin relieve (solo placa)")] None = 2,
    [DisplayName("Automático (detecta líneas o bordes)")] Auto = 3
}

public enum ProjectionAxis
{
    [DisplayName("Vista superior (proyectar en Z)")] Z = 0,
    [DisplayName("Vista frontal (proyectar en Y)")] Y = 1,
    [DisplayName("Vista lateral (proyectar en X)")] X = 2
}

public enum HandleType
{
    [DisplayName("Sin asa")] None = 0,
    [DisplayName("Puente arqueado")] Bridge = 1
}

[AttributeUsage(AttributeTargets.Field)]
public sealed class DisplayNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

public static class EnumDisplay
{
    public static string ToDisplay(this Enum value)
    {
        var fi = value.GetType().GetField(value.ToString());
        var attr = fi?.GetCustomAttributes(typeof(DisplayNameAttribute), false).FirstOrDefault() as DisplayNameAttribute;
        return attr?.Name ?? value.ToString();
    }
}

public sealed class OptionItem<T>(T value, string label)
{
    public T Value { get; } = value;
    public string Label { get; } = label;
    public override string ToString() => Label;
}

/// <summary>Todas las opciones del cortador. Notifica cambios para la UI y se serializa en el proyecto.</summary>
public sealed class CutterConfig : INotifyPropertyChanged
{
    private readonly Dictionary<string, object?> _values = new();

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
        TargetWidthMm = Math.Clamp(TargetWidthMm, 30, 160);
        SmoothingLevel = Math.Clamp(SmoothingLevel, 0, 4);
        SimplifyToleranceMm = Math.Clamp(SimplifyToleranceMm, 0.01, 0.2);
        ContourMaxVertices = Math.Clamp(ContourMaxVertices, 16, 2000);
        MinIslandAreaMm2 = Math.Clamp(MinIslandAreaMm2, 0, 150);
        Threshold = Math.Clamp(Threshold, 0, 255);
        CleanupRadiusPx = Math.Clamp(CleanupRadiusPx, 0, 4);
        ModelResolution = Math.Clamp(ModelResolution, 128, 1024);
        ModelRotationDeg = Math.Clamp(ModelRotationDeg, 0, 180);
        CutHeightMm = Math.Clamp(CutHeightMm, 8, 45);
        WallThicknessMm = Math.Clamp(WallThicknessMm, 0.8, 4);
        EdgeBevelWidthMm = Math.Clamp(EdgeBevelWidthMm, 0, 1.5);
        EdgeBevelHeightMm = Math.Clamp(EdgeBevelHeightMm, 0.2, 5);
        FlangeWidthMm = Math.Clamp(FlangeWidthMm, 0.5, 8);
        FlangeThicknessMm = Math.Clamp(FlangeThicknessMm, 0.8, 6);
        StampRecessMm = Math.Clamp(StampRecessMm, 1, 15);
        StampPlateThicknessMm = Math.Clamp(StampPlateThicknessMm, 0.8, 4);
        DetailThreshold = Math.Clamp(DetailThreshold, 0, 255);
        DetailHeightMm = Math.Clamp(DetailHeightMm, 0.4, 3);
        DetailWidthMm = Math.Clamp(DetailWidthMm, 0.8, 4);
        DetailMarginMm = Math.Clamp(DetailMarginMm, 0, 6);
        DetailSimplifyMm = Math.Clamp(DetailSimplifyMm, 0.05, 0.5);
        HandleHeightMm = Math.Clamp(HandleHeightMm, 5, 35);
        HandleDiameterMm = Math.Clamp(HandleDiameterMm, 3, 12);
        HandleAngleDeg = Math.Clamp(HandleAngleDeg, 0, 180);
        HandleFootLiftMm = Math.Clamp(HandleFootLiftMm, 0.3, 3);
    }

    /// <summary>Applied by the AI assistant. Unknown keys are ignored; values are clamped to the safe range.</summary>
    public List<string> ApplyPartial(IDictionary<string, object?> patch)
    {
        var applied = new List<string>();
        var props = typeof(CutterConfig).GetProperties()
            .Where(p => p.CanWrite && p.Name != nameof(AppliedFromAi))
            .ToDictionary(p => p.Name, p => p, StringComparer.OrdinalIgnoreCase);

        foreach (var (key, raw) in patch)
        {
            if (raw is null) continue;
            if (!props.TryGetValue(key, out var prop))
            {
                var canonical = CanonicalAlias(key);
                if (canonical is null || !props.TryGetValue(canonical, out prop)) continue;
            }
            if (prop is null) continue;
            try
            {
                object? value;
                if (prop.PropertyType.IsEnum)
                {
                    if (raw is string s)
                    {
                        // Accept both exact names and display labels (case-insensitive, accent-insensitive enough).
                        var names = Enum.GetNames(prop.PropertyType);
                        var match = names.FirstOrDefault(n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase) ||
                                                             string.Equals(EnumDisplayName(prop.PropertyType, n), s, StringComparison.OrdinalIgnoreCase));
                        if (match is null)
                        {
                            // Accept common Spanish aliases / numeric values.
                            if (int.TryParse(s, out int num)) value = Enum.ToObject(prop.PropertyType, num);
                            else continue;
                        }
                        else value = Enum.Parse(prop.PropertyType, match);
                    }
                    else if (raw is System.Text.Json.JsonElement je)
                    {
                        if (je.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            var s2 = je.GetString()!;
                            var e = TryParseEnum(prop.PropertyType, s2);
                            if (e is null) continue;
                            value = e;
                        }
                        else if (je.ValueKind == System.Text.Json.JsonValueKind.Number) value = Enum.ToObject(prop.PropertyType, je.GetInt32());
                        else continue;
                    }
                    else value = Enum.ToObject(prop.PropertyType, Convert.ToInt32(raw));
                }
                else if (prop.PropertyType == typeof(bool))
                {
                    value = raw switch
                    {
                        bool b => b,
                        string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("sí", StringComparison.OrdinalIgnoreCase) || s.Equals("si", StringComparison.OrdinalIgnoreCase),
                        System.Text.Json.JsonElement je when je.ValueKind is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False => je.GetBoolean(),
                        _ => Convert.ToBoolean(raw)
                    };
                }
                else if (prop.PropertyType == typeof(double))
                {
                    value = raw switch
                    {
                        System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.Number => je.GetDouble(),
                        System.Text.Json.JsonElement je when je.ValueKind == System.Text.Json.JsonValueKind.String && double.TryParse(je.GetString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
                        string s when double.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d2) => d2,
                        _ => Convert.ToDouble(raw, System.Globalization.CultureInfo.InvariantCulture)
                    };
                }
                else value = Convert.ChangeType(raw, prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture);

                prop.SetValue(this, value);
                applied.Add(prop.Name);
            }
            catch
            {
                // Ignore malformed individual values; the rest of the patch still applies.
            }
        }
        if (applied.Count > 0) AppliedFromAi?.Invoke(this, EventArgs.Empty);
        return applied;
    }

    private static string? CanonicalAlias(string key)
    {
        string k = key.Trim().ToLowerInvariant().Replace("_", "").Replace("-", "").Replace(" ", "");
        return k switch
        {
            "wallheight" or "wallheightmm" or "height" or "heightmm" or "altura" or "alturamm" or "alturacortador" => nameof(CutHeightMm),
            "wallthickness" or "wallthicknessmm" or "thickness" or "grosor" or "grosorpared" or "grosorparedmm" => nameof(WallThicknessMm),
            "width" or "widthmm" or "targetwidth" or "ancho" or "anchomm" or "tamano" or "tamaño" or "sizemm" => nameof(TargetWidthMm),
            "smoothing" or "smooth" or "suavizado" => nameof(SmoothingLevel),
            "autocontourdetail" or "autodetail" or "poligonosautomaticos" => nameof(AutoContourDetail),
            "contourmaxvertices" or "maxvertices" or "maxpolygons" or "maxpoligonos" or "numerodepoligonos" => nameof(ContourMaxVertices),
            "preservecorners" or "preservesquinas" or "conservaresquinas" => nameof(PreserveCorners),
            "flange" or "flangeenabled" or "reborde" => nameof(FlangeEnabled),
            "flangewidth" or "flangewidthmm" or "anchodereborde" or "rebordeancho" => nameof(FlangeWidthMm),
            "flangethickness" or "flangethicknessmm" or "grosordereborde" => nameof(FlangeThicknessMm),
            "stamp" or "stampenabled" or "sello" => nameof(StampEnabled),
            "upsidedown" or "flipforprint" or "bocaabajo" or "estampabocaabajo" => nameof(StampExportUpsideDown),
            "handle" or "handleenabled" or "asa" => nameof(HandleType),
            "bevelwidth" or "bevel" or "bisel" or "biselancho" => nameof(EdgeBevelWidthMm),
            "bevelheight" => nameof(EdgeBevelHeightMm),
            "detailheight" or "relievealtura" => nameof(DetailHeightMm),
            "detailwidth" or "relieveancho" => nameof(DetailWidthMm),
            _ => null
        };
    }

    private static object? TryParseEnum(Type enumType, string text)
    {
        foreach (var name in Enum.GetNames(enumType))
        {
            if (string.Equals(name, text, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(EnumDisplayName(enumType, name), text, StringComparison.OrdinalIgnoreCase))
                return Enum.Parse(enumType, name);
        }
        return null;
    }

    private static string EnumDisplayName(Type enumType, string name)
    {
        var fi = enumType.GetField(name);
        var attr = fi?.GetCustomAttributes(typeof(DisplayNameAttribute), false).FirstOrDefault() as DisplayNameAttribute;
        return attr?.Name ?? name;
    }

    public event EventHandler? AppliedFromAi;

    public CutterConfig Clone()
    {
        var c = new CutterConfig();
        c.CopyFrom(this);
        return c;
    }

    public void CopyFrom(CutterConfig other)
    {
        foreach (var p in typeof(CutterConfig).GetProperties().Where(p => p.CanWrite && p.Name != nameof(AppliedFromAi)))
            p.SetValue(this, p.GetValue(other));
    }

    /// <summary>Returns a compact dictionary of the current parameters for the AI context.</summary>
    public Dictionary<string, object?> ToContextDictionary()
    {
        var d = new Dictionary<string, object?>();
        foreach (var p in typeof(CutterConfig).GetProperties().Where(p => p.CanWrite && p.Name != nameof(AppliedFromAi)))
        {
            var v = p.GetValue(this);
            d[p.Name] = p.PropertyType.IsEnum ? v?.ToString() : v;
        }
        return d;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
