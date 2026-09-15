using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class PluginSettings : INotifyPropertyChanged
{
    public static string SettingsPath => Path.Combine(JsonFile.Dir, "settings.json");

    // Nulled-out legacy calibration keys must disappear from the file rather than being
    // written back as `null` — see the Legacy* properties below.
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Guards SettingsPath against concurrent Load/Save — Save() is called from the UI
    // thread on every settings field edit and on every preset load, and unsynchronized
    // File.WriteAllText calls can interleave and corrupt the file. (AlignmentLoop's
    // learned samples no longer come through here at all — they go to calibration.json
    // under its own lock. See CalibrationStore.)
    private static readonly object _fileLock = new();

    // Set<T> calls Save() on every property assignment — including the assignments
    // System.Text.Json makes while Load() is deserializing below. The calibration
    // buffers used to be declared (and so assigned) last, so those nested Saves wrote
    // the half-built object — correct scalars, still-empty buffers — straight over the
    // good file, silently wiping the learned coefficients at every NINA start
    // (diagnosed 2026-08-31 from IMAGINGPC's settings.json). The buffers have since
    // moved to their own file, but the hazard itself hasn't gone away — a nested Save
    // would still commit a partly-assigned settings document — so the deserialize stays
    // suppressed.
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

    private int _postMoveResultsToSkip = 1;
    /// <summary>
    /// TEMPORARY item-15 workaround (0–3): after each correction, how many TPPA results received
    /// after the move's DONE to discard before one is accepted as the post-move reading. The first
    /// comes from an exposure TPPA started while the motors were still running. 0 restores the old
    /// behaviour. Deliberately not part of presets; every session log header prints it.
    /// </summary>
    public int PostMoveResultsToSkip { get => _postMoveResultsToSkip; set => Set(ref _postMoveResultsToSkip, Math.Clamp(value, 0, 3)); }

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

    // ── Learned calibration ───────────────────────────────────────────────────
    /// <summary>
    /// The learned coefficient and ALT backlash buffers. Persisted in calibration.json,
    /// not here — see <see cref="CalibrationStore"/> for why they were split out.
    /// </summary>
    [JsonIgnore] public CalibrationStore Calibration { get; private set; } = new();

    // Calibration used to live in settings.json under these three keys. They are kept
    // only so an existing file can be migrated to calibration.json on first load (see
    // AttachCalibration below), and are nulled once that has happened — JsonOpts drops
    // nulls, so they vanish from the file rather than lingering as empty arrays that a
    // future reader might mistake for real state. The older arcmin-valued
    // "BacklashSamplesAlt" key is not read at all: it was superseded by the step-valued
    // buffer, and STJ ignores unknown properties.
    [JsonPropertyName("CoeffSamplesAz")]         public List<double>? LegacyCoeffSamplesAz     { get; set; }
    [JsonPropertyName("CoeffSamplesAlt")]        public List<double>? LegacyCoeffSamplesAlt    { get; set; }
    [JsonPropertyName("BacklashStepSamplesAlt")] public List<double>? LegacyBacklashStepSamplesAlt { get; set; }

    // ── Persistence ───────────────────────────────────────────────────────────
    public static PluginSettings Load()
    {
        lock (_fileLock)
        {
            // Candidates come newest-first: a leftover .tmp whose atomic rename failed
            // is offered ahead of the committed file, and a corrupt one just falls
            // through to the next. See JsonFile.ReadCandidates.
            foreach (var (json, fromTmp) in JsonFile.ReadCandidates(SettingsPath))
            {
                PluginSettings? settings;
                try { settings = DeserializeQuiet(json); }
                catch (Exception ex)
                {
                    JsonFile.Log(
                        $"Load() could not parse {(fromTmp ? "settings.json.tmp" : "settings.json")}: " +
                        $"{ex.GetType().Name}: {ex.Message}\n" +
                        $"Raw content: {(json.Length > 500 ? json[..500] + "…" : json)}");
                    continue;
                }
                if (settings is null) continue;

                if (fromTmp)
                {
                    JsonFile.Log($"Load() recovered settings from {JsonFile.TmpOf(SettingsPath)} " +
                                 "(a previous Save()'s atomic rename had failed, leaving newer state stuck in .tmp)");
                    JsonFile.TryCommitTmp(SettingsPath);
                }

                settings.AttachCalibration();
                return settings;
            }

            var fresh = new PluginSettings();
            fresh.AttachCalibration();
            return fresh;
        }
    }

    /// <summary>
    /// Bind the separately-persisted calibration, migrating it out of this settings file
    /// the first time (calibration.json absent, legacy keys present). The originals are
    /// only dropped once calibration.json is confirmed written — if that write fails, the
    /// settings file keeps them and the migration simply retries on the next load.
    /// </summary>
    private void AttachCalibration()
    {
        var migrating = !CalibrationStore.Exists && HasLegacyCalibration;

        Calibration = CalibrationStore.Load();

        if (migrating)
        {
            Calibration.CoeffSamplesAz.AddRange(LegacyCoeffSamplesAz ?? new List<double>());
            Calibration.CoeffSamplesAlt.AddRange(LegacyCoeffSamplesAlt ?? new List<double>());
            Calibration.BacklashStepSamplesAlt.AddRange(LegacyBacklashStepSamplesAlt ?? new List<double>());

            if (!Calibration.Save()) return;   // keep the originals; try again next load

            JsonFile.Log(
                "Load() migrated learned calibration out of settings.json into calibration.json " +
                $"(AZ n={Calibration.CoeffSamplesAz.Count}, ALT n={Calibration.CoeffSamplesAlt.Count}, " +
                $"backlash n={Calibration.BacklashStepSamplesAlt.Count})");
        }

        // Either the samples are now in calibration.json, or that file was already
        // authoritative and these are a stale copy from before the split. Drop them.
        if (HasLegacyCalibration)
        {
            LegacyCoeffSamplesAz = LegacyCoeffSamplesAlt = LegacyBacklashStepSamplesAlt = null;
            Save();
        }
    }

    private bool HasLegacyCalibration =>
        LegacyCoeffSamplesAz is not null || LegacyCoeffSamplesAlt is not null || LegacyBacklashStepSamplesAlt is not null;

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

    /// <summary>
    /// Commit the settings document. Learned calibration is not part of it — that lives in
    /// calibration.json and is written by <see cref="CalibrationStore.Save"/>, so a failure
    /// here (as on IMAGINGPC all through 2026-08-31, where every rename was denied) can no
    /// longer cost a night of learning.
    /// </summary>
    public void Save()
    {
        lock (_fileLock)
        {
            if (_suppressSave) return;
            JsonFile.TryWrite(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
        }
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
