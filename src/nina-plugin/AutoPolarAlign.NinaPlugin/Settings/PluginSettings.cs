using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

using AstroCore.Persistence;

namespace AutoPolarAlign.NinaPlugin.Settings;

public class PluginSettings : INotifyPropertyChanged
{
    public static string SettingsPath => Path.Combine(ApaFiles.Store.Dir, "settings.json");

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
    // (diagnosed 2026-08-31 from the imaging PC's settings.json). The buffers have since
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

    private bool _autoConnect = true;
    /// <summary>Connect to <see cref="ComPort"/> at NINA start and keep connected. Machine setting — not in presets.</summary>
    public bool AutoConnect { get => _autoConnect; set => Set(ref _autoConnect, value); }

    private string _advancedApiUrl = "ws://localhost:1888/v2/tppa";
    public string AdvancedApiUrl { get => _advancedApiUrl; set => Set(ref _advancedApiUrl, value); }

    // ── Alignment loop ────────────────────────────────────────────────────────
    private int _maxIterations = 10;
    public int MaxIterations { get => _maxIterations; set => Set(ref _maxIterations, value); }

    private int _probeSteps = 5000;
    public int ProbeSteps { get => _probeSteps; set => Set(ref _probeSteps, value); }

    // ── Convergence algorithm (alg2: level-based correction) ──────────────────
    // An axis entering an iteration between two levels has one job: get below the next
    // level down. Crossing it ends that axis's work for the iteration; crossing the
    // lowest level converges it. See docs/alg2.md.
    public static readonly int[] DefaultLevelsArcsec = { 40, 90, 900 };

    /// <summary>Hard cap on level count — each one draws a reference line on the error chart.</summary>
    public const int MaxLevels = 6;

    /// <summary>
    /// Fewest levels the algorithm can work with. Two is not arbitrary: with a single level
    /// every axis is in the top band, so there is no level *below* its target and rule 8 — the
    /// skipped-band check — can never fire. One correction that jumps from degrees to a few
    /// arcseconds would then be accepted as converged, which is the 2026-09-08 failure that
    /// rule 8 exists to reject.
    /// </summary>
    public const int MinLevels = 2;

    private List<int>? _levelsArcsec;
    private string?    _levelsError;

    /// <summary>
    /// Why the last levels edit was rejected, or null. Shown under the field; the editor reverts
    /// to the levels still in force.
    /// </summary>
    [JsonIgnore]
    public string? LevelsError
    {
        get => _levelsError;
        private set
        {
            if (_levelsError == value) return;
            _levelsError = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsError)));
        }
    }

    /// <summary>
    /// Error levels in arcseconds, ascending. <c>levels[0]</c> is the convergence threshold
    /// (the old Floor) and <c>levels[1]</c> the old Ceiling; anything above the last one is the
    /// unbounded top band. Always normalised — positive, sorted, deduped, at most
    /// <see cref="MaxLevels"/>. Null on a pre-alg2 settings file, which triggers migration
    /// from Floor/Ceiling in <see cref="MigrateLevels"/>.
    /// </summary>
    public List<int> LevelsArcsec
    {
        // Self-healing: a hand-edited or pre-alg2 file that yields fewer than MinLevels falls
        // back to the defaults here, so LevelsArcsec[0] is always safe to index.
        get
        {
            if (_levelsArcsec is null || _levelsArcsec.Count < MinLevels)
                _levelsArcsec = new List<int>(DefaultLevelsArcsec);
            return _levelsArcsec;
        }
        set
        {
            var normalised = NormaliseLevels(value);
            if (normalised.Count < MinLevels)
            {
                // Refuse rather than silently invent a second level: keep what is in force and
                // say why. Re-raising LevelsText reverts the editor to the live value.
                LevelsError = $"Needs at least {MinLevels} levels — keeping {LevelsText}. " +
                              "With one level there is no band below the target, so a single implausible " +
                              "correction would be accepted as converged.";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsText)));
                return;
            }

            LevelsError = null;
            if (_levelsArcsec is not null && _levelsArcsec.SequenceEqual(normalised)) return;
            _levelsArcsec = normalised;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsArcsec)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsText)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsArcmin)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsHint)));
            Save();
        }
    }

    /// <summary>
    /// UI-facing editor form: space-separated levels in the largest whole unit each one allows,
    /// e.g. "40 90 15m". See <see cref="ParseLevels"/> for what it accepts back.
    /// </summary>
    [JsonIgnore]
    public string LevelsText
    {
        get => string.Join(" ", LevelsArcsec.Select(FormatLevel));
        set
        {
            var levels = ParseLevels(value, out var rejected);

            // A list with an unreadable token in it is refused whole, even when the readable ones
            // would have been enough. Applying the good half would leave a configuration nobody
            // chose, and the point of showing the error is that the user fixes the typo.
            if (rejected.Count > 0)
            {
                LevelsError =
                    $"Could not read {string.Join(", ", rejected.Select(t => $"\"{t}\""))} — keeping {LevelsText}. " +
                    "Levels are e.g. 40 (arcsec), 1.5 (arcmin), 90m, 2d — separated by spaces, since " +
                    "a comma is a decimal point here.";
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsText)));
                return;
            }

            LevelsArcsec = levels;   // the too-few-levels check lives in that setter
        }
    }

    /// <summary>The levels in arcminutes, the unit the loop and TPPA work in.</summary>
    [JsonIgnore]
    public double[] LevelsArcmin => LevelsArcsec.Select(v => v / 60.0).ToArray();

    /// <summary>
    /// Convergence threshold in arcmin — the lowest level. Also the gate below which
    /// <c>ComputeSteps</c> returns 0 and a coefficient sample is too small to trust.
    /// </summary>
    [JsonIgnore]
    public double FloorArcmin => LevelsArcsec[0] / 60.0;

    /// <summary>
    /// Parses the editor's level list. Each token carries its own unit:
    /// <list type="bullet">
    /// <item><c>40s</c> <c>40"</c> — arcseconds</item>
    /// <item><c>1.5m</c> <c>1.5'</c> — arcminutes</item>
    /// <item><c>2d</c> <c>2°</c> — degrees</item>
    /// <item><c>40</c> — a bare <b>integer</b> is arcseconds</item>
    /// <item><c>1.5</c> — a bare <b>decimal</b> is arcminutes</item>
    /// </list>
    /// so <c>40 1.5 90m 2d</c> is 40", 90", 90' and 2°. Both <c>.</c> and <c>,</c> are decimal
    /// separators, which is why a comma cannot also separate tokens — use spaces (or <c>;</c>).
    /// Values are rounded to whole arcseconds, well below anything TPPA can resolve.
    /// <para>
    /// Whether a bare token is "decimal" is judged on how it was <i>written</i>, not its value:
    /// <c>2.0</c> is 2 arcminutes, <c>2</c> is 2 arcseconds. The rule is then visible in the text
    /// rather than hidden in the arithmetic.
    /// </para>
    /// Unparseable tokens are ignored, and the result may be too short to be usable — that is the
    /// caller's to judge, so a typo cannot quietly become a working configuration.
    /// </summary>
    public static List<int> ParseLevels(string? text) => ParseLevels(text, out _);

    /// <inheritdoc cref="ParseLevels(string?)"/>
    /// <param name="rejected">
    /// Tokens that could not be read, or that came out zero or negative. They are reported rather
    /// than dropped: silently ignoring one would leave the user running a level list they did not
    /// type — <c>40 90 oops 900</c> would become <c>40 90 15m</c> with nothing said.
    /// </param>
    public static List<int> ParseLevels(string? text, out List<string> rejected)
    {
        var parsed = new List<int>();
        rejected = new List<string>();

        foreach (var raw in (text ?? "").Split(new[] { ' ', '\t', '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var tok = raw.Trim();
            if (tok.Length == 0) continue;

            double toArcsec = 0;   // 0 = no explicit unit yet
            switch (tok[^1])
            {
                case 's' or 'S' or '"':  toArcsec = 1;    tok = tok[..^1]; break;
                case 'm' or 'M' or '\'': toArcsec = 60;   tok = tok[..^1]; break;
                case 'd' or 'D' or '°':  toArcsec = 3600; tok = tok[..^1]; break;
            }

            if (toArcsec == 0)
                toArcsec = tok.Contains('.') || tok.Contains(',') ? 60 : 1;

            if (!double.TryParse(tok.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
            {
                rejected.Add(raw.Trim());
                continue;
            }

            // Also catches a value so small it rounds away: 0.4s is not a level, it is a typo.
            int arcsec = (int)Math.Round(v * toArcsec);
            if (arcsec <= 0)
            {
                rejected.Add(raw.Trim());
                continue;
            }

            parsed.Add(arcsec);
        }

        return NormaliseLevels(parsed);
    }

    /// <summary>
    /// Renders one level in the largest unit that keeps it whole, so the editor shows
    /// <c>40 90 15m 2d</c> rather than <c>40 90 900 7200</c>. Round-trips through
    /// <see cref="ParseLevels"/> exactly.
    /// </summary>
    public static string FormatLevel(int arcsec)
        => arcsec % 3600 == 0 ? $"{arcsec / 3600}d"
         : arcsec % 60   == 0 ? $"{arcsec / 60}m"
         : arcsec.ToString(CultureInfo.InvariantCulture);

    /// <summary>Positive, sorted, deduplicated, at most <see cref="MaxLevels"/>. May be empty.</summary>
    public static List<int> NormaliseLevels(IEnumerable<int>? levels)
        => (levels ?? Enumerable.Empty<int>())
            .Where(v => v > 0)
            .Distinct()
            .OrderBy(v => v)
            .Take(MaxLevels)
            .ToList();

    /// <summary>
    /// Rule 11, as a sizing hint rather than a warning. Crossing a band of ratio r takes
    /// ceil(log r / log(1/(1-aggr))) corrections, which is the useful number when spacing levels
    /// against the aggressiveness.
    /// <para>
    /// It is deliberately NOT an error. Exhausting <see cref="MaxCorrectionsPerIteration"/> is not
    /// a stall: the iteration simply ends, and the next one re-measures and carries on from the
    /// improved error, so a band needing more corrections than the cap just costs one extra
    /// iteration to cross. Note also that the count assumes an error entering at the very TOP of
    /// the band, which for a wide top band never happens — a 2°20' start reaches 90" in ~11
    /// corrections at 35%, not the 26 that crossing the whole 90"–6000000" span would take.
    /// </para>
    /// </summary>
    /// <returns>A per-band summary, or null when there is no bounded band to describe.</returns>
    public static string? DescribeBands(IReadOnlyList<int> levels, int aggressivenessPercent, int maxCorrectionsPerIteration)
    {
        if (levels is null || levels.Count < 2) return null;
        double keep = 1.0 - Math.Clamp(aggressivenessPercent, 1, 99) / 100.0;
        var    bands = new List<string>();
        bool   anyOverCap = false;

        for (int i = 0; i + 1 < levels.Count; i++)
        {
            double ratio  = (double)levels[i + 1] / levels[i];
            int    needed = (int)Math.Ceiling(Math.Log(ratio) / Math.Log(1.0 / keep));
            anyOverCap |= needed > maxCorrectionsPerIteration;
            bands.Add($"{FormatLevel(levels[i])}→{FormatLevel(levels[i + 1])} ({ratio:F1}x) ≈{needed}");
        }

        var text = $"Corrections to cross each band at {aggressivenessPercent}%, entering at the top of it: " +
                   string.Join(", ", bands) + ".";
        if (anyOverCap)
            text += $" A band needing more than Max corrections/iter ({maxCorrectionsPerIteration}) is not a stall — " +
                    "it just takes an extra iteration to cross.";
        return text;
    }

    /// <summary>Live band sizing hint for the current settings. Bound by the Options page.</summary>
    [JsonIgnore]
    public string? LevelsHint => DescribeBands(LevelsArcsec, AggressivenessPercent, MaxCorrectionsPerIteration);

    private int _maxCorrectionsPerIteration = 5;
    /// <summary>Cap on inner-loop TPAA cycles per outer iteration.</summary>
    public int MaxCorrectionsPerIteration
    {
        get => _maxCorrectionsPerIteration;
        set { Set(ref _maxCorrectionsPerIteration, value); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsHint))); }
    }

    private int _aggressivenessPercent = 50;
    /// <summary>
    /// Correction target (1–100%): what fraction of the remaining error each correction aims
    /// to close. Applied in every band — alg2 has one inner loop, not an aggressive and a
    /// precise branch, and the old Damper multiplier folded into this single number.
    /// Below 100% it is what keeps a correction from overshooting into a sign change.
    /// </summary>
    public int AggressivenessPercent
    {
        get => _aggressivenessPercent;
        set { Set(ref _aggressivenessPercent, Math.Clamp(value, 1, 100)); PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LevelsHint))); }
    }

    private int _postMoveResultsToSkip = 1;
    /// <summary>
    /// TEMPORARY item-15 workaround (0–3): after each correction, how many TPPA results received
    /// after the move's DONE to discard before one is accepted as the post-move reading. The first
    /// comes from an exposure TPPA started while the motors were still running. 0 restores the old
    /// behaviour. Deliberately not part of presets; every session log header prints it.
    /// </summary>
    public int PostMoveResultsToSkip { get => _postMoveResultsToSkip; set => Set(ref _postMoveResultsToSkip, Math.Clamp(value, 0, 3)); }

    private int _postMoveSettleReads = 0;
    /// <summary>
    /// Data collection (0–5, 2026-10-13): TPPA results to keep reading after the accepted post-move
    /// one, each logged with its change from it, the last becoming the reading the loop uses. Shows
    /// whether the mount is still moving after the motors stop — the question behind the follow-up
    /// pushes running long. ~2.5 s each per correction; 0 = off. Not part of presets.
    /// Off by default since 2026-10-18: over 10-15 → 10-17 every settle read stayed within 0.04' of
    /// the accepted one — the mount does not keep moving after the motors stop; the stored motion
    /// comes out on the TPPA restart's slews instead.
    /// </summary>
    public int PostMoveSettleReads { get => _postMoveSettleReads; set => Set(ref _postMoveSettleReads, Math.Clamp(value, 0, 5)); }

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

    // Pre-alg2 keys, read once to seed LevelsArcsec and then nulled so they vanish from the
    // file (JsonOpts drops nulls). DamperPercent needs no property at all — deleting it is
    // enough, since STJ ignores unknown keys on read and simply stops writing the key.
    [JsonPropertyName("FloorArcmin")]   public double? LegacyFloorArcmin   { get; set; }
    [JsonPropertyName("CeilingArcmin")] public double? LegacyCeilingArcmin { get; set; }

    /// <summary>
    /// Seeds <see cref="LevelsArcsec"/> from a pre-alg2 file's Floor and Ceiling, then drops both
    /// keys. A 15' level is appended deliberately: migrating to Floor+Ceiling alone (N=2) would
    /// ask a single TPPA session to drive an arbitrarily large error all the way down to Floor on
    /// in-cycle reads, which is more aggressive than anything the old code did. See docs/alg2.md.
    /// </summary>
    private void MigrateLevels()
    {
        bool hasLegacy = LegacyFloorArcmin is not null || LegacyCeilingArcmin is not null;

        if (_levelsArcsec is null && hasLegacy)
        {
            var seed = new List<int>();
            if (LegacyFloorArcmin   is > 0) seed.Add((int)Math.Round(LegacyFloorArcmin.Value   * 60.0));
            if (LegacyCeilingArcmin is > 0) seed.Add((int)Math.Round(LegacyCeilingArcmin.Value * 60.0));
            seed.Add(900);
            _levelsArcsec = NormaliseLevels(seed);
            ApaFiles.Store.Log($"Load() migrated Floor/Ceiling to alg2 levels: {string.Join(" ", _levelsArcsec)} (arcsec)");
        }

        if (hasLegacy)
        {
            LegacyFloorArcmin = LegacyCeilingArcmin = null;
            Save();
        }
    }

    // ── Persistence ───────────────────────────────────────────────────────────
    public static PluginSettings Load()
    {
        lock (_fileLock)
        {
            // Candidates come newest-first: a leftover .tmp whose atomic rename failed
            // is offered ahead of the committed file, and a corrupt one just falls
            // through to the next. See ApaFiles.Store.ReadCandidates.
            foreach (var (json, fromTmp) in ApaFiles.Store.ReadCandidates(SettingsPath))
            {
                PluginSettings? settings;
                try { settings = DeserializeQuiet(json); }
                catch (Exception ex)
                {
                    ApaFiles.Store.Log(
                        $"Load() could not parse {(fromTmp ? "settings.json.tmp" : "settings.json")}: " +
                        $"{ex.GetType().Name}: {ex.Message}\n" +
                        $"Raw content: {(json.Length > 500 ? json[..500] + "…" : json)}");
                    continue;
                }
                if (settings is null) continue;

                if (fromTmp)
                {
                    ApaFiles.Store.Log($"Load() recovered settings from {JsonFile.TmpOf(SettingsPath)} " +
                                 "(a previous Save()'s atomic rename had failed, leaving newer state stuck in .tmp)");
                    JsonFile.TryCommitTmp(SettingsPath);
                }

                settings.MigrateLevels();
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

            ApaFiles.Store.Log(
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
    /// here (as on the imaging PC all through 2026-08-31, where every rename was denied) can no
    /// longer cost a night of learning.
    /// </summary>
    public void Save()
    {
        lock (_fileLock)
        {
            if (_suppressSave) return;
            ApaFiles.Store.TryWrite(SettingsPath, JsonSerializer.Serialize(this, JsonOpts));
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
