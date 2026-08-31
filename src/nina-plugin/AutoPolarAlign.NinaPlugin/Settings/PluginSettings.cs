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

    // Guards SettingsPath against concurrent Load/Save — Save() is called both from the
    // UI thread (every settings field edit) and from AlignmentLoop's background task
    // (after every learned correction), and unsynchronized File.WriteAllText calls can
    // interleave and corrupt the file.
    private static readonly object _fileLock = new();

    // Set<T> calls Save() on every property assignment — including the assignments
    // System.Text.Json makes while Load() is deserializing below. The calibration
    // buffers are declared (and so assigned) last, so those nested Saves wrote the
    // half-built object — correct scalars, still-empty buffers — straight over the
    // good file. That silently wiped the learned coefficients at every NINA start
    // (diagnosed 2026-08-31 from IMAGINGPC's settings.json). Suppressed for the
    // duration of the deserialize instead.
    [ThreadStatic] private static bool _suppressSave;

    private static readonly Lazy<PluginSettings> _instance = new(Load);

    /// <summary>Shared instance — loaded once and used by both the dockable VM and the plugin Options page.</summary>
    public static PluginSettings Instance => _instance.Value;

    // ── Connection ────────────────────────────────────────────────────────────
    private string _comPort = "";
    public string ComPort { get => _comPort; set => Set(ref _comPort, value); }

    private string _advancedApiUrl = "ws://localhost:1888/v2/tppa";
    public string AdvancedApiUrl { get => _advancedApiUrl; set => Set(ref _advancedApiUrl, value); }

    // ── Alignment loop ────────────────────────────────────────────────────────
    private int _maxIterations = 10;
    public int MaxIterations { get => _maxIterations; set => Set(ref _maxIterations, value); }

    private int _probeSteps = 5000;
    public int ProbeSteps { get => _probeSteps; set => Set(ref _probeSteps, value); }

    // ── Convergence algorithm ─────────────────────────────────────────────────
    private double _floorArcmin = 0.5;   // 30 arcsec — practical precision limit of TPPA
    /// <summary>Per-axis error below which a correction is considered complete.</summary>
    public double FloorArcmin
    {
        get => _floorArcmin;
        set
        {
            if (_floorArcmin == value) return;
            _floorArcmin = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FloorArcmin)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FloorArcsec)));
            Save();
        }
    }

    /// <summary>UI-facing "Tolerance" field (arcsec) — editable form of <see cref="FloorArcmin"/>.</summary>
    [JsonIgnore]
    public double FloorArcsec
    {
        get => FloorArcmin * 60.0;
        set => FloorArcmin = value / 60.0;
    }

    private double _ceilingArcmin = 1.0;
    /// <summary>
    /// Per-axis error above which an axis is corrected aggressively rather than precisely
    /// this iteration (see <see cref="AggressivenessPercent"/>), and above which a starting
    /// iteration reading disqualifies an otherwise-below-Floor result from being declared
    /// converged (one more outer iteration is fired to confirm instead). Independent of
    /// Floor — no longer derived as a multiple of it.
    /// </summary>
    public double CeilingArcmin { get => _ceilingArcmin; set => Set(ref _ceilingArcmin, value); }

    private int _maxCorrectionsPerIteration = 5;
    /// <summary>Cap on inner-loop TPAA cycles per outer iteration.</summary>
    public int MaxCorrectionsPerIteration { get => _maxCorrectionsPerIteration; set => Set(ref _maxCorrectionsPerIteration, value); }

    private int _aggressivenessPercent = 50;
    /// <summary>
    /// Correction target (1–100%) used for an axis whose iteration-start error is above
    /// Ceiling: what fraction of the current error to close per correction, e.g. 50% leaves
    /// roughly half the error remaining before the iteration is torn down and re-measured
    /// fresh. An axis whose iteration-start error is at or below Ceiling always targets 100%
    /// (all the way to zero) regardless of this setting.
    /// </summary>
    public int AggressivenessPercent { get => _aggressivenessPercent; set => Set(ref _aggressivenessPercent, Math.Clamp(value, 1, 100)); }

    private int _damperPercent = 70;
    /// <summary>
    /// Multiplier (1–100%) applied to every computed step count, on top of whatever
    /// correction target Aggressiveness selected, to guard against overshoot from
    /// coefficient/plate-solve noise.
    /// </summary>
    public int DamperPercent { get => _damperPercent; set => Set(ref _damperPercent, Math.Clamp(value, 1, 100)); }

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

    private string _tpaaFilterName = "Current";
    /// <summary>"Current" means keep the active filter; any other value switches to that filter before imaging.</summary>
    public string TpaaFilterName { get => _tpaaFilterName; set => Set(ref _tpaaFilterName, value); }

    // ── Step cap ──────────────────────────────────────────────────────────────
    private long _maxSteps = 100_000L;
    /// <summary>Hard cap on the number of steps sent per correction (both axes).</summary>
    public long MaxSteps { get => _maxSteps; set => Set(ref _maxSteps, value); }

    // ── Calibration buffers (persisted across sessions, 20 items each) ───────
    // Modified in bulk by AlignmentLoop — no INotifyPropertyChanged wrapper.
    public List<double> CoeffSamplesAz     { get; set; } = new();
    public List<double> CoeffSamplesAlt    { get; set; } = new();
    // ALT backlash is mechanical dead travel — a step quantity, not an angular one.
    // Stored in steps (renamed from the old arcmin-valued BacklashSamplesAlt, whose key
    // old settings.json files may still carry; STJ ignores it and the buffer relearns).
    public List<double> BacklashStepSamplesAlt { get; set; } = new();

    // ── Persistence ───────────────────────────────────────────────────────────
    public static PluginSettings Load()
    {
        lock (_fileLock)
        {
            var tmpPath = SettingsPath + ".tmp";

            // A leftover .tmp newer than the committed file means a previous Save()'s
            // write succeeded but its atomic rename over SettingsPath failed silently
            // (see Save() below — this used to be a bare `catch {}`, so it never
            // showed up anywhere and the committed file just fell further and further
            // behind the true learned state). Recover from it instead of loading stale
            // — or, in the worst case seen 2026-07-10, completely blank — data.
            if (File.Exists(tmpPath) &&
                (!File.Exists(SettingsPath) || IsNewer(tmpPath, SettingsPath)))
            {
                try
                {
                    var recovered = DeserializeQuiet(File.ReadAllText(tmpPath));
                    if (recovered is not null)
                    {
                        LogPersistence($"Load() recovered from {tmpPath} " +
                            "(a previous Save()'s atomic rename had failed silently, leaving newer state stuck in .tmp)");
                        // Try to commit the recovered state properly so future loads
                        // don't need this recovery path again. If the rename still
                        // fails, we've at least returned the correct state for this run.
                        try { File.Move(tmpPath, SettingsPath, overwrite: true); } catch { }
                        return recovered;
                    }
                }
                catch { /* .tmp is corrupt — fall through and try the committed file instead */ }
            }

            string? json = null;
            try
            {
                if (File.Exists(SettingsPath))
                {
                    json = File.ReadAllText(SettingsPath);
                    return DeserializeQuiet(json) ?? new PluginSettings();
                }
            }
            catch (Exception ex)
            {
                LogPersistence(
                    $"Load() failed, falling back to defaults (all settings incl. learned coefficients reset): " +
                    $"{ex.GetType().Name}: {ex.Message}\n" +
                    $"Raw content: {(json is null ? "(file unreadable)" : json.Length > 500 ? json[..500] + "…" : json)}");
            }
            return new PluginSettings();
        }
    }

    /// <summary>
    /// Deserialize without letting <see cref="Set{T}"/>'s per-property <see cref="Save"/>
    /// fire for the half-built object — see <c>_suppressSave</c>.
    /// </summary>
    private static PluginSettings? DeserializeQuiet(string json)
    {
        _suppressSave = true;
        try     { return JsonSerializer.Deserialize<PluginSettings>(json); }
        finally { _suppressSave = false; }
    }

    private static bool IsNewer(string a, string b) => File.GetLastWriteTimeUtc(a) > File.GetLastWriteTimeUtc(b);

    // Both Load() falling back to defaults and Save() failing to commit are otherwise
    // invisible — no exception reaches the caller and the on-screen coefficient banner
    // still reads from the (correct) in-memory Settings object regardless. This is the
    // only record either happened, so it's written directly to disk rather than routed
    // through the VM's session log (which doesn't exist yet this early in startup, and
    // which Save() failures — called from deep inside AlignmentLoop — have no access to).
    private static void LogPersistence(string message)
    {
        try
        {
            var logDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "NINA", "AutoPolarAlign", "logs");
            Directory.CreateDirectory(logDir);
            var logPath = Path.Combine(logDir, "settings_load_errors.log");
            File.AppendAllText(logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n\n");
        }
        catch { }
    }

    public void Save() => Save(allowClearCalibration: false);

    /// <param name="allowClearCalibration">
    /// True only for an explicit "Reset Learning" (<see cref="Alignment.AlignmentLoop.ResetAll"/>).
    /// Any other caller trying to replace on-disk calibration samples with empty buffers is
    /// refused and logged — that only ever happens through a bug, and it cost three sessions'
    /// worth of learned coefficients before the mid-deserialize Save was found (2026-08-31).
    /// </param>
    public void Save(bool allowClearCalibration)
    {
        lock (_fileLock)
        {
            if (_suppressSave) return;

            if (!allowClearCalibration && CalibrationIsEmpty() && DiskHasCalibration())
            {
                LogPersistence(
                    "Save() refused: in-memory calibration buffers are empty but settings.json " +
                    "still holds samples — refusing to clobber learned coefficients. Only an " +
                    "explicit Reset Learning may clear them.");
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
                // Write to a temp file then rename over the real one — an interleaved
                // concurrent write or a mid-write crash can only corrupt the temp file,
                // never the live settings.json that Load() reads on next startup.
                var tmpPath = SettingsPath + ".tmp";
                File.WriteAllText(tmpPath, JsonSerializer.Serialize(this, JsonOpts));
                File.Move(tmpPath, SettingsPath, overwrite: true);
            }
            catch (Exception ex)
            {
                // Previously a bare `catch {}` — a failed rename here silently left the
                // true state stuck in .tmp with zero indication anywhere. Now logged,
                // and Load()'s .tmp-recovery path above picks the state back up on the
                // next Load() instead of it quietly regressing to stale/blank data.
                LogPersistence($"Save() failed to commit settings.json: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private bool CalibrationIsEmpty() =>
        CoeffSamplesAz.Count == 0 && CoeffSamplesAlt.Count == 0 && BacklashStepSamplesAlt.Count == 0;

    /// <summary>True if the committed settings.json holds calibration samples worth protecting.</summary>
    private static bool DiskHasCalibration()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return false;
            var onDisk = DeserializeQuiet(File.ReadAllText(SettingsPath));
            return onDisk is not null && !onDisk.CalibrationIsEmpty();
        }
        catch { return false; }   // unreadable or corrupt — nothing there to protect
    }

    // ── INotifyPropertyChanged ────────────────────────────────────────────────
    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        Save();
    }
}
