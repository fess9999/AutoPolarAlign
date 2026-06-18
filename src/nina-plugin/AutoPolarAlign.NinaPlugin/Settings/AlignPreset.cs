using System.Text.Json;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class AlignPreset
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public string Name { get; set; } = "";

    // ── Alignment loop ────────────────────────────────────────────────────────
    public double ToleranceArcsec            { get; set; } = 60;
    public int    MaxIterations              { get; set; } = 10;
    public int    ProbeSteps                 { get; set; } = 5000;
    public double ThresholdArcmin            { get; set; } = 0.167;
    public double ConvergenceN               { get; set; } = 12;
    public int    MaxCorrectionsPerIteration { get; set; } = 5;
    public int    MaxProbeRetries            { get; set; } = 3;
    public int    CorrectionPercent          { get; set; } = 70;
    public long   MaxSteps                   { get; set; } = 100_000;

    // ── TPAA imaging ──────────────────────────────────────────────────────────
    public double ExposureSeconds   { get; set; } = 3;
    public int    Gain              { get; set; } = 100;
    public int    Binning           { get; set; } = 1;
    public int    TpaaAzimuthDeg    { get; set; } = 300;
    public int    TpaaAltitudeDeg   { get; set; } = 45;
    public int    TpaaTimeoutSeconds { get; set; } = 120;
    public string TpaaFilterName    { get; set; } = "Current";

    // Retained for JSON backward-compat (old preset files may have these fields) but
    // never applied — learned coefficients are hardware calibration, not session settings.
    public double? LearnedCoeffAz  { get; set; }
    public double? LearnedCoeffAlt { get; set; }

    public static AlignPreset From(string name, PluginSettings s) => new()
    {
        Name                      = name,
        ToleranceArcsec           = s.ToleranceArcsec,
        MaxIterations             = s.MaxIterations,
        ProbeSteps                = s.ProbeSteps,
        ThresholdArcmin           = s.ThresholdArcmin,
        ConvergenceN              = s.ConvergenceN,
        MaxCorrectionsPerIteration = s.MaxCorrectionsPerIteration,
        MaxProbeRetries           = s.MaxProbeRetries,
        CorrectionPercent         = s.CorrectionPercent,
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
        s.ToleranceArcsec           = ToleranceArcsec;
        s.MaxIterations             = MaxIterations;
        s.ProbeSteps                = ProbeSteps;
        s.ThresholdArcmin           = ThresholdArcmin;
        s.ConvergenceN              = ConvergenceN;
        s.MaxCorrectionsPerIteration = MaxCorrectionsPerIteration;
        s.MaxProbeRetries           = MaxProbeRetries;
        s.CorrectionPercent         = CorrectionPercent;
        s.MaxSteps                  = MaxSteps;
        s.ExposureSeconds           = ExposureSeconds;
        s.Gain                      = Gain;
        s.Binning                   = Binning;
        s.TpaaAzimuthDeg            = TpaaAzimuthDeg;
        s.TpaaAltitudeDeg           = TpaaAltitudeDeg;
        s.TpaaTimeoutSeconds        = TpaaTimeoutSeconds;
        s.TpaaFilterName            = TpaaFilterName;
        // LearnedCoeffAz/Alt intentionally NOT applied — coefficients are mount-specific
        // hardware calibration and must not be overwritten by a session preset.
    }

    public string ToJson() => JsonSerializer.Serialize(this, JsonOpts);
    public static AlignPreset? FromJson(string json)
    {
        try { return JsonSerializer.Deserialize<AlignPreset>(json); }
        catch { return null; }
    }
}
