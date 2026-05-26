using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class PluginSettings : INotifyPropertyChanged
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NINA", "AutoPolarAlign", "settings.json");

    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    // ── Connection ────────────────────────────────────────────────────────────
    private string _comPort = "";
    public string ComPort { get => _comPort; set => Set(ref _comPort, value); }

    private string _advancedApiUrl = "ws://localhost:1888/v2/tppa";
    public string AdvancedApiUrl { get => _advancedApiUrl; set => Set(ref _advancedApiUrl, value); }

    // ── Alignment loop ────────────────────────────────────────────────────────
    private double _toleranceArcsec = 60.0;   // legacy — kept for backward compat
    public double ToleranceArcsec { get => _toleranceArcsec; set => Set(ref _toleranceArcsec, value); }

    private int _maxIterations = 10;
    public int MaxIterations { get => _maxIterations; set => Set(ref _maxIterations, value); }

    private int _probeSteps = 5000;
    public int ProbeSteps { get => _probeSteps; set => Set(ref _probeSteps, value); }

    private double _noiseFloorArcmin = 0.2;
    public double NoiseFloorArcmin { get => _noiseFloorArcmin; set => Set(ref _noiseFloorArcmin, value); }

    private double _correctionFactor = 0.8;
    public double CorrectionFactor { get => _correctionFactor; set => Set(ref _correctionFactor, value); }

    // SafetyRetractSteps and SeekRangeSteps are no longer used by AlignmentLoop
    // (retract+seek is now handled inside MOVE AZ L/R firmware command).
    // Kept in settings for backward compat with any saved JSON files.
    private int _safetyRetractSteps = 200;
    public int SafetyRetractSteps { get => _safetyRetractSteps; set => Set(ref _safetyRetractSteps, value); }

    private int _seekRangeSteps = 400;
    public int SeekRangeSteps { get => _seekRangeSteps; set => Set(ref _seekRangeSteps, value); }

    // ── Convergence algorithm ─────────────────────────────────────────────────
    private double _thresholdArcmin = 0.333;  // ~20 arcsec
    /// <summary>Per-axis error below which a correction is considered complete.</summary>
    public double ThresholdArcmin { get => _thresholdArcmin; set => Set(ref _thresholdArcmin, value); }

    private double _convergenceN = 3.0;
    /// <summary>
    /// N multiplier: convergence is declared only when the iteration's starting error
    /// was ≤ N × ThresholdArcmin. Prevents declaring done after a lucky correction
    /// from a large initial error.
    /// </summary>
    public double ConvergenceN { get => _convergenceN; set => Set(ref _convergenceN, value); }

    private int _maxCorrectionsPerIteration = 5;
    /// <summary>Cap on inner-loop TPAA cycles per outer iteration.</summary>
    public int MaxCorrectionsPerIteration { get => _maxCorrectionsPerIteration; set => Set(ref _maxCorrectionsPerIteration, value); }

    private int _maxProbeRetries = 3;
    /// <summary>How many times to double ProbeSteps if the cold-start probe is too small.</summary>
    public int MaxProbeRetries { get => _maxProbeRetries; set => Set(ref _maxProbeRetries, value); }

    // ── TPAA imaging ──────────────────────────────────────────────────────────
    private double _exposureSeconds = 3.0;
    public double ExposureSeconds { get => _exposureSeconds; set => Set(ref _exposureSeconds, value); }

    private int _gain = 100;
    public int Gain { get => _gain; set => Set(ref _gain, value); }

    private int _binning = 1;
    public int Binning { get => _binning; set => Set(ref _binning, value); }

    private int _tpaaAzimuthDeg = 300;
    public int TpaaAzimuthDeg { get => _tpaaAzimuthDeg; set => Set(ref _tpaaAzimuthDeg, value); }

    private int _tpaaAltitudeDeg = 45;
    public int TpaaAltitudeDeg { get => _tpaaAltitudeDeg; set => Set(ref _tpaaAltitudeDeg, value); }

    private int _tpaaTimeoutSeconds = 120;
    public int TpaaTimeoutSeconds { get => _tpaaTimeoutSeconds; set => Set(ref _tpaaTimeoutSeconds, value); }

    // ── TPAA Simulation ───────────────────────────────────────────────────────
    private bool   _simulationMode;
    public  bool   SimulationMode           { get => _simulationMode;            set => Set(ref _simulationMode,            value); }
    private double _simInitialAzError  = 5.0;
    public  double SimInitialAzError        { get => _simInitialAzError;         set => Set(ref _simInitialAzError,         value); }
    private double _simInitialAltError = 2.0;
    public  double SimInitialAltError       { get => _simInitialAltError;        set => Set(ref _simInitialAltError,        value); }
    private double _simTrueStepsAz     = 230.0;
    public  double SimTrueStepsPerArcminAz  { get => _simTrueStepsAz;           set => Set(ref _simTrueStepsAz,            value); }
    private double _simTrueStepsAlt    = 180.0;
    public  double SimTrueStepsPerArcminAlt { get => _simTrueStepsAlt;          set => Set(ref _simTrueStepsAlt,           value); }
    private double _simNoise           = 0.08;
    public  double SimNoiseArcmin           { get => _simNoise;                  set => Set(ref _simNoise,                  value); }
    private int    _simDelay           = 500;
    public  int    SimPlateSolveDelayMs     { get => _simDelay;                  set => Set(ref _simDelay,                  value); }

    // ── Persistence ───────────────────────────────────────────────────────────
    public static PluginSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize<PluginSettings>(json) ?? new PluginSettings();
            }
        }
        catch { }
        return new PluginSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
        }
        catch { }
    }

    // ── INotifyPropertyChanged ────────────────────────────────────────────────
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
