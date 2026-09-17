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

    // ── TPAA imaging ──────────────────────────────────────────────────────────
    public double ExposureSeconds   { get; set; } = 3;
    public int    Gain              { get; set; } = 100;
    public int    Binning           { get; set; } = 1;
    public int    TpaaAzimuthDeg    { get; set; } = 300;
    public int    TpaaAltitudeDeg   { get; set; } = 45;
    public int    TpaaTimeoutSeconds { get; set; } = 120;
    public string TpaaFilterName    { get; set; } = "Current";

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
        TpaaAzimuthDeg            = s.TpaaAzimuthDeg,
        TpaaAltitudeDeg           = s.TpaaAltitudeDeg,
        TpaaTimeoutSeconds        = s.TpaaTimeoutSeconds,
        TpaaFilterName            = s.TpaaFilterName,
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
        s.TpaaAzimuthDeg            = TpaaAzimuthDeg;
        s.TpaaAltitudeDeg           = TpaaAltitudeDeg;
        s.TpaaTimeoutSeconds        = TpaaTimeoutSeconds;
        s.TpaaFilterName            = TpaaFilterName;
    }

    /// <summary>
    /// This preset's levels, seeding them from a pre-alg2 preset's Floor/Ceiling when the file
    /// predates the array. Same shape as <c>PluginSettings.MigrateLevels</c>, including the
    /// appended 15' level — see alg2.md for why N=2 is not an acceptable migration target.
    /// </summary>
    public List<int> EffectiveLevels()
    {
        if (LevelsArcsec is { Count: > 0 }) return PluginSettings.NormaliseLevels(LevelsArcsec);

        var seed = new List<int>();
        if (LegacyFloorArcmin   is > 0) seed.Add((int)Math.Round(LegacyFloorArcmin.Value   * 60.0));
        if (LegacyCeilingArcmin is > 0) seed.Add((int)Math.Round(LegacyCeilingArcmin.Value * 60.0));
        if (seed.Count == 0) return PluginSettings.NormaliseLevels(null);
        seed.Add(900);
        return PluginSettings.NormaliseLevels(seed);
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
    public static AlignPreset? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AlignPreset>(json); }
        catch { return null; }
    }
}
