namespace Cortador3D.Models;

public sealed record CutterPresetInfo(string Tag, string Title, string Description);

/// <summary>Quick presets shared by the desktop window and the CLI.</summary>
public static class CutterPresets
{
    public static IReadOnlyList<CutterPresetInfo> All { get; } = new[]
    {
        new CutterPresetInfo("classic", "Clásico", "Cortador estándar: pared de 2 mm, 18 mm de alto y reborde de agarre."),
        new CutterPresetInfo("stamp", "Con sello", "Cortador con placa y relieve para estampar la galleta; exportación boca abajo sin soportes."),
        new CutterPresetInfo("handle", "Con asa", "Cortador alto con asa puente."),
        new CutterPresetInfo("mini", "Mini", "Cortador compacto de 55 mm."),
        new CutterPresetInfo("bare", "Sin reborde", "Pared limpia de 1,8 mm sin reborde exterior.")
    };

    public static bool Apply(CutterConfig config, string tag)
    {
        string key = (tag ?? "").Trim().ToLowerInvariant();
        // Common base for every preset.
        config.EdgeStyle = EdgeStyle.DoubleBevel;
        config.EdgeBevelWidthMm = 0.6;
        config.EdgeBevelHeightMm = 1.5;
        config.HandleType = HandleType.None;
        config.StampEnabled = false;
        switch (key)
        {
            case "classic":
                config.WallThicknessMm = 2.0;
                config.CutHeightMm = 18;
                config.FlangeEnabled = true;
                config.FlangePosition = FlangePosition.Top;
                config.FlangeWidthMm = 3.0;
                config.FlangeThicknessMm = 2.0;
                return true;
            case "stamp":
                config.WallThicknessMm = 2.0;
                config.CutHeightMm = Math.Max(config.CutHeightMm, 20);
                config.FlangeEnabled = true;
                config.FlangePosition = FlangePosition.Top;
                config.FlangeWidthMm = 3.0;
                config.FlangeThicknessMm = 2.0;
                config.StampEnabled = true;
                config.StampRecessMm = 4.5;
                config.StampPlateThicknessMm = 1.6;
                config.DetailHeightMm = 1.2;
                config.DetailWidthMm = 1.6;
                config.DetailMarginMm = 1.2;
                config.StampExportUpsideDown = true;
                if (config.DetailMode == DetailMode.None) config.DetailMode = DetailMode.Auto;
                return true;
            case "handle":
                config.WallThicknessMm = 2.0;
                config.CutHeightMm = Math.Max(config.CutHeightMm, 22);
                config.FlangeEnabled = true;
                config.FlangePosition = FlangePosition.Top;
                config.FlangeWidthMm = 3.0;
                config.FlangeThicknessMm = 2.0;
                config.HandleType = HandleType.Bridge;
                config.HandleHeightMm = 14;
                config.HandleDiameterMm = 7;
                config.HandleAngleDeg = 0;
                return true;
            case "mini":
                config.TargetWidthMm = 55;
                config.WallThicknessMm = 1.6;
                config.CutHeightMm = 14;
                config.EdgeBevelWidthMm = 0.4;
                config.EdgeBevelHeightMm = 1.2;
                config.FlangeEnabled = true;
                config.FlangePosition = FlangePosition.Top;
                config.FlangeWidthMm = 2.2;
                config.FlangeThicknessMm = 1.6;
                return true;
            case "bare":
                config.WallThicknessMm = 1.8;
                config.CutHeightMm = 18;
                config.FlangeEnabled = false;
                config.EdgeStyle = EdgeStyle.OuterBevel;
                config.EdgeBevelWidthMm = 0.5;
                config.EdgeBevelHeightMm = 1.5;
                return true;
            default:
                return false;
        }
    }
}
