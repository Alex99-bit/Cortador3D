using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace Cortador3D.Models;

public sealed partial class CutterConfig
{
    private static readonly PropertyInfo[] ConfigProperties = typeof(CutterConfig)
        .GetProperties()
        .Where(p => p.CanWrite && p.Name != nameof(AppliedFromAi))
        .ToArray();

    private static readonly PropertyInfo[] NumericProperties = ConfigProperties
        .Where(p => p.PropertyType == typeof(double))
        .ToArray();

    private static readonly Dictionary<string, PropertyInfo> PropertiesByName = ConfigProperties
        .ToDictionary(p => p.Name, p => p, StringComparer.OrdinalIgnoreCase);

    /// <summary>Applied by the AI assistant. Unknown keys are ignored; values are clamped to the safe range.</summary>
    public List<string> ApplyPartial(IDictionary<string, object?> patch)
    {
        var applied = new List<string>();
        foreach (var (key, raw) in patch)
        {
            if (raw is null) continue;
            if (!TryResolveProperty(key, out var prop)) continue;
            try
            {
                if (!TryConvertValue(prop.PropertyType, raw, out object? value)) continue;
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

    private static bool TryResolveProperty(string key, out PropertyInfo property)
    {
        if (!PropertiesByName.TryGetValue(key, out property!))
        {
            var canonical = CanonicalAlias(key);
            if (canonical is null || !PropertiesByName.TryGetValue(canonical, out property!))
                return false;
        }
        return true;
    }

    private static bool TryConvertValue(Type targetType, object raw, out object? value)
    {
        value = null;
        if (targetType.IsEnum)
        {
            if (raw is string s)
            {
                // Accept exact names, display labels and numeric values.
                var match = TryParseEnum(targetType, s);
                if (match is not null) { value = match; return true; }
                if (int.TryParse(s, out int num)) { value = Enum.ToObject(targetType, num); return true; }
                return false;
            }
            if (raw is JsonElement je)
            {
                if (je.ValueKind == JsonValueKind.String)
                {
                    value = TryParseEnum(targetType, je.GetString()!);
                    return value is not null;
                }
                if (je.ValueKind == JsonValueKind.Number)
                {
                    value = Enum.ToObject(targetType, je.GetInt32());
                    return true;
                }
                return false;
            }
            value = Enum.ToObject(targetType, Convert.ToInt32(raw));
            return true;
        }
        if (targetType == typeof(bool))
        {
            value = raw switch
            {
                bool b => b,
                string s => s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" ||
                            s.Equals("sí", StringComparison.OrdinalIgnoreCase) || s.Equals("si", StringComparison.OrdinalIgnoreCase),
                JsonElement je when je.ValueKind is JsonValueKind.True or JsonValueKind.False => je.GetBoolean(),
                _ => Convert.ToBoolean(raw)
            };
            return true;
        }
        if (targetType == typeof(double))
        {
            value = raw switch
            {
                JsonElement je when je.ValueKind == JsonValueKind.Number => je.GetDouble(),
                JsonElement je when je.ValueKind == JsonValueKind.String &&
                                   double.TryParse(je.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var d) => d,
                string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var d2) => d2,
                _ => Convert.ToDouble(raw, CultureInfo.InvariantCulture)
            };
            return true;
        }
        value = Convert.ChangeType(raw, targetType, CultureInfo.InvariantCulture);
        return true;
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
        foreach (var p in ConfigProperties)
            p.SetValue(this, p.GetValue(other));
    }

    /// <summary>Returns a compact dictionary of the current parameters for the AI context.</summary>
    public Dictionary<string, object?> ToContextDictionary()
    {
        var d = new Dictionary<string, object?>();
        foreach (var p in ConfigProperties)
        {
            var v = p.GetValue(this);
            d[p.Name] = p.PropertyType.IsEnum ? v?.ToString() : v;
        }
        return d;
    }
}
