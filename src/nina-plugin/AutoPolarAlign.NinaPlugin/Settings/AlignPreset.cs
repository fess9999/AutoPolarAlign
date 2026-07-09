using System.Text.Json;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class AlignPreset
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string Name { get; set; } = "";

    // ── Alignment loop ────────────────────────────────────────────────────────
    public int    MaxIterations              { get; set; } = 10;
    public int    ProbeSteps                 { get; set; } = 5000;
    public double FloorArcmin                { get; set; } = 0.167;
    public double CeilingArcmin              { get; set; } = 1.0;
    public int    MaxCorrectionsPerIteration { get; set; } = 5;
    public int    AggressivenessPercent      { get; set; } = 50;
    public int    DamperPercent              { get; set; } = 70;
    public long   MaxSteps                   { get; set; } = 100_000;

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
        FloorArcmin               = s.FloorArcmin,
        CeilingArcmin             = s.CeilingArcmin,
        MaxCorrectionsPerIteration = s.MaxCorrectionsPerIteration,
        AggressivenessPercent     = s.AggressivenessPercent,
        DamperPercent             = s.DamperPercent,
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
        s.FloorArcmin               = FloorArcmin;
        s.CeilingArcmin             = CeilingArcmin;
        s.MaxCorrectionsPerIteration = MaxCorrectionsPerIteration;
        s.AggressivenessPercent     = AggressivenessPercent;
        s.DamperPercent             = DamperPercent;
        s.MaxSteps                  = MaxSteps;
        s.ExposureSeconds           = ExposureSeconds;
        s.Gain                      = Gain;
        s.Binning                   = Binning;
        s.TpaaAzimuthDeg            = TpaaAzimuthDeg;
        s.TpaaAltitudeDeg           = TpaaAltitudeDeg;
        s.TpaaTimeoutSeconds        = TpaaTimeoutSeconds;
        s.TpaaFilterName            = TpaaFilterName;
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
    public static AlignPreset? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AlignPreset>(json); }
        catch { return null; }
    }
}
