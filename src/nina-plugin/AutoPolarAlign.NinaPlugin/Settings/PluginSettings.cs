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
    private double _toleranceArcsec = 60.0;   // 60 arcsec = 1 arcmin default
    public double ToleranceArcsec { get => _toleranceArcsec; set => Set(ref _toleranceArcsec, value); }

    private int _maxIterations = 10;
    public int MaxIterations { get => _maxIterations; set => Set(ref _maxIterations, value); }

    private int _probeSteps = 1000;
    public int ProbeSteps { get => _probeSteps; set => Set(ref _probeSteps, value); }

    private double _noiseFloorArcmin = 0.2;
    public double NoiseFloorArcmin { get => _noiseFloorArcmin; set => Set(ref _noiseFloorArcmin, value); }

    private double _correctionFactor = 0.8;
    public double CorrectionFactor { get => _correctionFactor; set => Set(ref _correctionFactor, value); }

    private int _safetyRetractSteps = 200;
    public int SafetyRetractSteps { get => _safetyRetractSteps; set => Set(ref _safetyRetractSteps, value); }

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
