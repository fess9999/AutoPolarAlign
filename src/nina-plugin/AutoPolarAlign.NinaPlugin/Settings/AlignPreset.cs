using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class AlignPreset
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string Name { get; set; } = "";

    // ── Alignment loop ────────────────────────────────────────────────────────
    public int    MaxIterations              { get; set; } = 10;
    public int    ProbeSteps                 { get; set; } = 5000;
    public int    MaxCorrectionsPerIteration { get; set; } = 5;
    public int    AggressivenessPercent      { get; set; } = 50;
    public long   MaxSteps                   { get; set; } = 100_000;

    /// <summary>
    /// alg2 error levels, ascending arcseconds. Null in a pre-alg2 preset file, where
    /// <see cref="LegacyFloorArcmin"/>/<see cref="LegacyCeilingArcmin"/> seed it instead.
    /// </summary>
    public List<int>? LevelsArcsec { get; set; }

    // Pre-alg2 keys. Read for migration, never written back (null + WhenWritingNull).
    // DamperPercent is simply gone: unknown keys are ignored on read and dropped on write.
    [JsonPropertyName("FloorArcmin")]   public double? LegacyFloorArcmin   { get; set; }
    [JsonPropertyName("CeilingArcmin")] public double? LegacyCeilingArcmin { get; set; }

    // ── TPPA imaging ──────────────────────────────────────────────────────────
    public double ExposureSeconds   { get; set; } = 3;
    public int    Gain              { get; set; } = 100;
    public int    Binning           { get; set; } = 1;
    public int    TppaAzimuthDeg    { get; set; } = 300;
    public int    TppaAltitudeDeg   { get; set; } = 45;
    public int    TppaTimeoutSeconds { get; set; } = 120;
    public string TppaFilterName    { get; set; } = "Current";

    public static AlignPreset From(string name, PluginSettings s) => new()
    {
        Name                      = name,
        MaxIterations             = s.MaxIterations,
        ProbeSteps                = s.ProbeSteps,
        LevelsArcsec              = new List<int>(s.LevelsArcsec),
        MaxCorrectionsPerIteration = s.MaxCorrectionsPerIteration,
        AggressivenessPercent     = s.AggressivenessPercent,
        MaxSteps                  = s.MaxSteps,
        ExposureSeconds           = s.ExposureSeconds,
        Gain                      = s.Gain,
        Binning                   = s.Binning,
        TppaAzimuthDeg            = s.TppaAzimuthDeg,
        TppaAltitudeDeg           = s.TppaAltitudeDeg,
        TppaTimeoutSeconds        = s.TppaTimeoutSeconds,
        TppaFilterName            = s.TppaFilterName,
    };

    public void ApplyTo(PluginSettings s)
    {
        s.MaxIterations             = MaxIterations;
        s.ProbeSteps                = ProbeSteps;
        s.LevelsArcsec              = EffectiveLevels();
        s.MaxCorrectionsPerIteration = MaxCorrectionsPerIteration;
        s.AggressivenessPercent     = AggressivenessPercent;
        s.MaxSteps                  = MaxSteps;
        s.ExposureSeconds           = ExposureSeconds;
        s.Gain                      = Gain;
        s.Binning                   = Binning;
        s.TppaAzimuthDeg            = TppaAzimuthDeg;
        s.TppaAltitudeDeg           = TppaAltitudeDeg;
        s.TppaTimeoutSeconds        = TppaTimeoutSeconds;
        s.TppaFilterName            = TppaFilterName;
    }

    /// <summary>
    /// This preset's levels, seeding them from a pre-alg2 preset's Floor/Ceiling when the file
    /// predates the array. Same shape as <c>PluginSettings.MigrateLevels</c>, including the
    /// appended 15' level — N=2 would ask one TPPA session to drive a large error all the way to the lowest level.
    /// </summary>
    public List<int> EffectiveLevels()
    {
        var own = PluginSettings.NormaliseLevels(LevelsArcsec);
        if (own.Count >= PluginSettings.MinLevels) return own;

        var seed = new List<int>();
        if (LegacyFloorArcmin   is > 0) seed.Add((int)Math.Round(LegacyFloorArcmin.Value   * 60.0));
        if (LegacyCeilingArcmin is > 0) seed.Add((int)Math.Round(LegacyCeilingArcmin.Value * 60.0));
        if (seed.Count > 0) seed.Add(900);

        var migrated = PluginSettings.NormaliseLevels(seed);
        // A preset too damaged to yield a usable array must not leave the previous preset's
        // levels in force — that would apply a mix of two presets.
        return migrated.Count >= PluginSettings.MinLevels
             ? migrated
             : new List<int>(PluginSettings.DefaultLevelsArcsec);
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
    public static AlignPreset? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AlignPreset>(json); }
        catch { return null; }
    }
}
