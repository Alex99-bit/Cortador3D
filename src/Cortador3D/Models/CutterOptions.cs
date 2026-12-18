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

/// <summary>Safe numeric range and slider step of a numeric cutter option.</summary>
public readonly record struct NumericOptionRange(double Min, double Max, double Step);

/// <summary>
/// Single source of truth for the numeric option bounds shared by the UI clamping,
/// the CLI <c>options</c> command and the AI parameter contract.
/// </summary>
public static class CutterOptionRanges
{
    private static readonly Dictionary<string, NumericOptionRange> Ranges = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TargetWidthMm"] = new(30, 160, 1),
        ["SmoothingLevel"] = new(0, 4, 1),
        ["SimplifyToleranceMm"] = new(0.01, 0.2, 0.005),
        ["ContourMaxVertices"] = new(16, 2000, 4),
        ["MinIslandAreaMm2"] = new(0, 150, 1),
        ["Threshold"] = new(0, 255, 1),
        ["CleanupRadiusPx"] = new(0, 4, 1),
        ["ModelResolution"] = new(128, 1024, 32),
        ["ModelRotationDeg"] = new(0, 180, 5),
        ["CutHeightMm"] = new(8, 45, 0.5),
        ["WallThicknessMm"] = new(0.8, 4, 0.1),
        ["EdgeBevelWidthMm"] = new(0, 1.5, 0.05),
        ["EdgeBevelHeightMm"] = new(0.2, 5, 0.1),
        ["FlangeWidthMm"] = new(0.5, 8, 0.25),
        ["FlangeThicknessMm"] = new(0.8, 6, 0.1),
        ["StampRecessMm"] = new(1, 15, 0.5),
        ["StampPlateThicknessMm"] = new(0.8, 4, 0.1),
        ["DetailThreshold"] = new(0, 255, 5),
        ["DetailHeightMm"] = new(0.4, 3, 0.1),
        ["DetailWidthMm"] = new(0.8, 4, 0.1),
        ["DetailMarginMm"] = new(0, 6, 0.1),
        ["DetailSimplifyMm"] = new(0.05, 0.5, 0.01),
        ["HandleHeightMm"] = new(5, 35, 1),
        ["HandleDiameterMm"] = new(3, 12, 0.5),
        ["HandleAngleDeg"] = new(0, 180, 5),
        ["HandleFootLiftMm"] = new(0.3, 3, 0.1)
    };

    public static bool TryGet(string propertyName, out NumericOptionRange range) => Ranges.TryGetValue(propertyName, out range);

    public static IEnumerable<KeyValuePair<string, NumericOptionRange>> All => Ranges;
}
