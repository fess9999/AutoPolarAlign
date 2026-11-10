using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;

namespace AutoPolarAlign.NinaPlugin.Alignment;

public sealed class IterationResult
{
    public int    Iteration          { get; init; }
    public double AzErrorBefore      { get; init; }
    public double AltErrorBefore     { get; init; }
    public double AzErrorAfter       { get; init; }
    public double AltErrorAfter      { get; init; }
    public double ErrorBefore        { get; init; }
    public double ErrorAfter         { get; init; }
    public double ImprovementFactor  { get; init; }
    public double? CoeffAz           { get; init; }
    public AzMotionModel? AzModel    { get; init; }
    public double? CoeffAlt          { get; init; }
    public string AzDirection        { get; init; } = "";
    public string AltDirection       { get; init; } = "";
    public long   AzSteps            { get; init; }
    public long   AltSteps           { get; init; }
    // The reading taken at the top of this outer iteration, before any correction —
    // distinct from AzErrorBefore/AltErrorBefore, which are the previous *inner* step's
    // result and only match this on the iteration's first inner correction.
    public double InitialAzError     { get; init; }
    public double InitialAltError    { get; init; }
    public double InitialTotalError  { get; init; }
}

public enum LoopStopReason { Converged, MaxIterations, Cancelled, Error }

public sealed class LoopCompletedArgs
{
    public LoopStopReason Reason        { get; init; }
    public double         FinalError    { get; init; }
    public int            Iterations    { get; init; }
    public string?        ErrorMessage  { get; init; }
}

public readonly record struct MotorPhaseInfo(string Phase, string AzDir, string AltDir, long StepsAz, long StepsAlt)
{
    public static readonly MotorPhaseInfo Idle = new("Idle", "", "", 0, 0);
}

/// <summary>
/// One fresh TPPA reading. Raised for <i>every</i> measurement the loop takes — the
/// iteration-start 3-point measure as well as each post-correction in-cycle read —
/// so consumers see readings in the order they actually arrived.
/// </summary>
/// <remarks>
/// This exists because <see cref="AlignmentLoop.IterationCompleted"/> only fires after a
/// <i>correction</i>. A converged run exits through the top-of-iteration gate, whose winning
/// measurement is never followed by an IterationCompleted, so a UI driven only by that event
/// is structurally unable to show the final result and freezes on the previous reading.
/// <paramref name="Label"/> matches the session log ("Initial", "Iter 3", "#3.1").
/// <paramref name="IsIterationStart"/> marks the fresh 3-point read that opens
/// <paramref name="Iteration"/>, as opposed to an in-cycle read after a correction.
/// </remarks>
public readonly record struct MeasurementInfo(
    string Label,
    double AzError,
    double AltError,
    double TotalError,
    string AzDirection,
    string AltDirection,
    int    Iteration,
    bool   IsIterationStart);

public sealed class AlignmentLoop
{
    private readonly IApaSerial     _arduino;
    private readonly ITppaClient    _tppa;
    private readonly PluginSettings _settings;

    // ── Learned coefficients ──────────────────────────────────────────────────
    // AZ is affine — take-up + slope, fitted from (steps, moved) pairs (AzMotionModel).
    // ALT is still a steps-per-arcmin ratio median.
    private AzMotionModel? _azModel;
    private readonly List<AzMoveSample> _azMoves = new();
    // True from an AZ reversal until the axis responds: the push screw is on the rod again, but
    // the play past the contact sensor is still being taken up, so those moves are not samples.
    private bool _azInReversalPlay;
    // Direction of the last AZ push ("L"/"R"), seeded at run start from the one before this run
    // (CalibrationStore.LastAzDir), null if never recorded. A change of direction is a reversal even
    // when the firmware reports pushTouch=1: with both screws on the rod (contact sensors fluttering)
    // the push screw touches, yet the play still has to be taken up — 2026-10-07 learned four R→L
    // dead-travel moves (6737 st, 0.13' in all) that way.
    private string? _lastAzDir;
    // True until this run's first AZ push: _lastAzDir then comes from before the run (across HOME AZ).
    private bool _lastAzDirFromEarlierRun;
    // The take-up the last clean AZ push of this iteration actually needed (steps − slope × moved).
    // Same-direction pushes do not each lose a fixed take-up: one that runs long leaves the next
    // needing less. Over the 24 follow-up pairs logged 2026-09-11 → 10-13 the ratio of push n
    // predicted push n+1 (Spearman +0.87), and the only two follow-ups that overshot 2× came right
    // after a long push (10-07 #2.2, 10-13 #2.2). The next push uses min(model take-up, this) —
    // never more, so a push that ran short changes nothing. Cleared at every iteration start (the
    // TPPA slews release the stored motion) and by any AZ push that is not a clean sample.
    private AzCarry? _azCarry;
    private readonly record struct AzCarry(double TakeUp, long Steps, double Moved, double Expected);
    // A carried take-up can be negative — the last push moved more than its steps explain — so
    // the plan can come out at or below zero. Push at least this much rather than skip AZ.
    private const long MinCarriedAzSteps = 100;
    // How the last AZ push was planned — for the per-push [push #I.K] line.
    private AzPlan? _lastAzPlan;
    private readonly record struct AzPlan(double TakeUp, double Slope, double Aim, string Source);
    private double? _stepsPerArcminAlt;
    private readonly List<double> _coeffSamplesAlt    = new();
    private readonly List<double> _backlashTotalStepsAlt  = new();
    private const int MaxSamples = 20;

    // Outlier clamp. A sample this far from the current estimate is almost certainly
    // plate-solve noise on the "before" reading rather than a real change in the
    // mechanism — see the three logged incidents (2026-07-10 8059 vs ~2150,
    // 2026-08-26 6452 vs ~2416, 2026-08-28 1229 vs ~700).
    private const double CoeffRejectLow  = 0.1;
    private const double CoeffRejectHigh = 10.0;
    // …but if the mechanism genuinely changes, every new sample looks like an outlier
    // and the loop would never re-learn. After this many consecutive rejections on an
    // axis, accept the next sample and let the buffer move.
    private const int CoeffMaxConsecutiveRejects = 3;

    private int _rejectStreakAlt;

    // ── ALT backlash tracking ─────────────────────────────────────────────────
    // AZ reversals are detected (firmware pushTouch, or a change of direction within the run) but
    // not compensated: their extra loss is not a constant — see LearnAz.
    // Firmware ALT state, read with GET BACKLASH at run start and then tracked through the run by
    // the same rule the firmware uses. Firmware 1.1 remembers its last direction in EEPROM, across
    // the reboot on every connect and across STOP — so this class need not persist anything.
    private long?                 _fwBacklashZ;       // SET BACKLASH Z value
    private string?               _fwAltDir;          // "UP" / "DOWN" / null = none remembered
    private bool                  _fwReportsAltDir;   // false on firmware < 1.1 → learning off
    private AltDeadTravelEpisode? _altEpisode;        // a reversal whose dead travel is still being measured
    private const int    MaxEpisodeMoves  = 6;
    private const double MaxBacklashSteps = 20000;   // firmware stores int16; observed 3000–4800

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;
    public event Action<MotorPhaseInfo>?    PhaseChanged;
    public event Action<MeasurementInfo>?   MeasurementReceived;

    /// <summary>
    /// Log-only lines (post-move timing, discarded / skipped / accepted results). Unlike
    /// <see cref="StatusChanged"/> these are not meant for the one-line UI status.
    /// </summary>
    public event Action<string>?            Diagnostic;

    public AlignmentLoop(IApaSerial arduino, ITppaClient tppa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tppa     = tppa;
        _settings = settings;
        _azMoves.AddRange(settings.Calibration.AzMoves);
        _coeffSamplesAlt.AddRange(settings.Calibration.CoeffSamplesAlt);
        _backlashTotalStepsAlt.AddRange(settings.Calibration.BacklashTotalStepsAlt);
        _azModel           = CurrentAzModel(settings);
        _stepsPerArcminAlt = _coeffSamplesAlt.Count > 0 ? Median(_coeffSamplesAlt) : (double?)null;
    }

    public void ResetAll()
    {
        _azModel           = null;
        _azInReversalPlay  = false;
        _lastAzDir         = null;
        _azCarry           = null;
        _stepsPerArcminAlt = null;
        _altEpisode        = null;
        _rejectStreakAlt   = 0;
        _azMoves.Clear();
        _coeffSamplesAlt.Clear();
        _backlashTotalStepsAlt.Clear();
        _settings.Calibration.Clear();
        // The only caller allowed to write empty calibration buffers over a populated
        // calibration.json — every other Save() is refused by the anti-clobber guard.
        _settings.Calibration.Save(allowClear: true);
    }

    // ── Main loop ─────────────────────────────────────────────────────────────

    public async Task RunAsync(CancellationToken ct)
    {
        TppaResult lastResult = default!;

        DiscardLegacyBacklashSamples();
        await ReadFirmwareAltStateAsync(ct);
        _altEpisode = null;
        // HOME AZ brings both screws to the rod, so pushTouch=1 whichever way this run pushes first —
        // but the mount stays loaded in the direction of the last push before it. 2026-10-15: the
        // 10-13 run ended pushing L; this run's first three R pushes (9346/8317/6758 st) moved
        // 0.20×/0.40×/0.41× of the model, ~12.5k st of play, and all three were learned. Every
        // first push against the previous direction since 10-03 lost 3.8k–15.5k st.
        _lastAzDir               = _settings.Calibration.LastAzDir;
        _lastAzDirFromEarlierRun = _lastAzDir is not null;

        Diagnostic?.Invoke(
            $"Levels (arcsec): {string.Join(" ", _settings.LevelsArcsec)}  ·  Aggressiveness {_settings.AggressivenessPercent}%  ·  " +
            $"MaxCorrectionsPerIteration {_settings.MaxCorrectionsPerIteration}  ·  MaxIterations {_settings.MaxIterations}");
        if (_settings.LevelsHint is string levelsHint)
            Diagnostic?.Invoke(levelsHint);

        Diagnostic?.Invoke(
            $"Post-move read policy: discard TPPA results received before a move's DONE, then skip " +
            $"{Math.Max(0, _settings.PostMoveResultsToSkip)} received after it (TEMPORARY item-15 workaround: " +
            $"the first one comes from an exposure TPPA started while the motors were running). " +
            $"Lines tagged [post-move #I.K].");

        for (int iteration = 1; iteration <= _settings.MaxIterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();

            // ── Iteration start: start TPPA and take the opening measurement ──
            TppaResult initial;
            try
            {
                StatusChanged?.Invoke(iteration == 1 ? "Starting TPPA…" : $"Iteration {iteration}: measuring…");
                var restartAt = DateTime.Now;
                await WithTppaTimeout("TPPA start", async t => { await _tppa.StartAlignmentAsync(t); return 0; }, ct);
                initial = await WithTppaTimeout($"Iter {iteration} measurement",
                    t => MeasureAsync($"Iter {iteration}", restartAt, t), ct);
                if (iteration > 1) LogRestartJump(iteration, lastResult, initial);
                lastResult = initial;
                LogMeasurement(iteration == 1 ? "Initial" : $"Iter {iteration}", initial, iteration, isIterationStart: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LoopCompleted?.Invoke(new LoopCompletedArgs
                    { Reason = LoopStopReason.Error, ErrorMessage = ex.Message });
                return;
            }

            // ── Per-axis band assignment, fixed for this iteration ────────────
            // Each axis has one job: get below the next level down. Band 1 (already under
            // the lowest level) is converged and takes no corrections. See docs/alg2.md.
            var levels = _settings.LevelsArcmin;
            var az     = AxisState.For("AZ",  initial.AzimuthError,  initial.AzDirection,  levels);
            var alt    = AxisState.For("ALT", initial.AltitudeError, initial.AltDirection, levels);

            // Convergence can be granted by the iteration-start reading alone (alg2 rule 6) —
            // without it a run that arrives already aligned, or one restarted after a sign
            // change put it under the lowest level, would have no way to finish.
            if (az.Converged && alt.Converged)
            {
                LoopCompleted?.Invoke(new LoopCompletedArgs
                {
                    Reason     = LoopStopReason.Converged,
                    FinalError = initial.TotalError,
                    Iterations = iteration - 1
                });
                await HomeScrewsAsync(ct);
                return;
            }

            StatusChanged?.Invoke($"Iteration {iteration}: {az.Describe()}, {alt.Describe()}");

            var current    = initial;
            int innerCount = 0;
            _azCarry       = null;   // the restart's slews have shaken out whatever the last push stored

            // ── Inner loop: correct each axis until it crosses its own target level ───
            while (innerCount < _settings.MaxCorrectionsPerIteration && !(az.Done && alt.Done))
            {
                ct.ThrowIfCancellationRequested();
                innerCount++;

                long azSteps  = az.Done  ? 0 : ComputeAzSteps(current.AzimuthError);
                long altSteps = alt.Done ? 0 : ComputeSteps(current.AltitudeError, _stepsPerArcminAlt, _settings.MaxSteps);

                if (azSteps == 0 && altSteps == 0) break;

                var before = current;
                DateTime moveSentAt = default, moveDoneAt = default;

                try
                {
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: AZ {az.Dir} {azSteps}st, " +
                        $"ALT {alt.Dir} {altSteps}st…");

                    // Before sending: a move that fails or is cancelled midway still loaded the mount.
                    if (azSteps > 0) _settings.Calibration.RecordAzPush(az.Dir);
                    _tppa.SuppressLog = true;
                    moveSentAt = DateTime.Now;
                    if (azSteps > 0 && altSteps > 0)
                    {
                        PhaseChanged?.Invoke(new("Both",    az.Dir, alt.Dir, azSteps, altSteps));
                        await _arduino.MoveBothAsync(az.Dir, azSteps, alt.Dir, altSteps, ct);
                    }
                    else if (azSteps > 0)
                    {
                        PhaseChanged?.Invoke(new("MoveAZ",  az.Dir, "",      azSteps, 0));
                        await _arduino.MoveAzAsync(az.Dir, azSteps, ct);
                    }
                    else
                    {
                        PhaseChanged?.Invoke(new("MoveALT", "",     alt.Dir, 0,       altSteps));
                        await _arduino.MoveAltAsync(alt.Dir, altSteps, ct);
                    }
                    moveDoneAt = DateTime.Now;
                    PhaseChanged?.Invoke(MotorPhaseInfo.Idle);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                        { Reason = LoopStopReason.Error, ErrorMessage = $"Motor error: {ex.Message}" });
                    return;
                }
                finally
                {
                    _tppa.SuppressLog = false;
                }

                // Mirrors the firmware's rule (motors.cpp motorsMove): it adds its compensation
                // exactly when it remembers a direction and this move goes the other way. _fwAltDir
                // was read from the firmware at run start and follows every ALT move since, so a
                // "reversal" here is precisely a move the firmware compensated.
                bool altReversal     = _fwReportsAltDir && altSteps > 0 && _fwAltDir is not null && _fwAltDir != alt.Dir;
                long altCompensation = altReversal && _fwBacklashZ > 0 ? _fwBacklashZ.Value : 0;
                if (altSteps > 0) _fwAltDir = alt.Dir;   // only actual moves, not skipped axes

                StatusChanged?.Invoke($"Iteration {iteration}.{innerCount}: measuring…");
                try
                {
                    // Not a queue drain: a drain cannot remove the result of an exposure that was
                    // still in progress when the move finished. See MeasureAfterMoveAsync.
                    current    = await WithTppaTimeout($"#{iteration}.{innerCount} measurement",
                        t => MeasureAfterMoveAsync($"#{iteration}.{innerCount}", before, moveSentAt, moveDoneAt, t), ct);
                    lastResult = current;
                    LogMeasurement($"#{iteration}.{innerCount}", current, iteration, isIterationStart: false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                        { Reason = LoopStopReason.Error, ErrorMessage = ex.Message });
                    return;
                }

                double? altCoeffUsed = _stepsPerArcminAlt;   // what altSteps was computed from, before this move updates it
                var    azPlan  = _lastAzPlan;
                string azClass = LearnAz(before, current, azSteps, az.Dir, azSteps > 0 ? _arduino.LastAzPushWasTouching : null);
                LogPush($"#{iteration}.{innerCount}", innerCount == 1, before, current,
                        azSteps, az.Dir, azPlan, azClass, altSteps, alt.Dir);
                // Read before UpdateAltBacklashAsync closes or opens an episode for this move.
                bool altInDeadTravel = altSteps > 0 && (altReversal || _altEpisode?.Dir == alt.Dir);
                UpdateCoefficients(before, current, altSteps, altInDeadTravel);
                await UpdateAltBacklashAsync(before, current, altSteps, alt.Dir, altReversal, altCompensation, altCoeffUsed, ct);

                // Judge each axis against its own target level (alg2 rules 5, 6, 8, 9). An axis
                // that crosses its target — or changes sign, or moves up a level, or jumps two
                // bands at once — is done for this iteration; the other keeps correcting.
                string label = $"Iteration {iteration}.{innerCount}";
                ClassifyAxis(az,  before.AzimuthError,  before.AzDirection,
                                  current.AzimuthError, current.AzDirection, azSteps,  label);
                ClassifyAxis(alt, before.AltitudeError, before.AltDirection,
                                  current.AltitudeError, current.AltDirection, altSteps, label);

                IterationCompleted?.Invoke(new IterationResult
                {
                    Iteration         = iteration,
                    AzErrorBefore     = before.AzimuthError,
                    AltErrorBefore    = before.AltitudeError,
                    AzErrorAfter      = current.AzimuthError,
                    AltErrorAfter     = current.AltitudeError,
                    ErrorBefore       = before.TotalError,
                    ErrorAfter        = current.TotalError,
                    ImprovementFactor = before.TotalError > 0
                                        ? before.TotalError / Math.Max(current.TotalError, 0.001)
                                        : 1.0,
                    CoeffAz           = _azModel?.StepsPerArcmin,
                    AzModel           = _azModel,
                    CoeffAlt          = _stepsPerArcminAlt,
                    AzDirection       = az.Dir,
                    AltDirection      = alt.Dir,
                    AzSteps           = azSteps,
                    AltSteps          = altSteps,
                    InitialAzError    = initial.AzimuthError,
                    InitialAltError   = initial.AltitudeError,
                    InitialTotalError = initial.TotalError,
                });

                if (az.Converged && alt.Converged)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                    {
                        Reason     = LoopStopReason.Converged,
                        FinalError = current.TotalError,
                        Iterations = iteration
                    });
                    await HomeScrewsAsync(ct);
                    return;
                }
            }

            if (innerCount >= _settings.MaxCorrectionsPerIteration)
            {
                StatusChanged?.Invoke(
                    $"Iteration {iteration}: reached MaxCorrectionsPerIteration ({_settings.MaxCorrectionsPerIteration}) — next iteration.");
            }

            // Next iteration opens fresh with StartAlignmentAsync + MeasureAsync.
        }

        LoopCompleted?.Invoke(new LoopCompletedArgs
        {
            Reason     = LoopStopReason.MaxIterations,
            FinalError = lastResult.TotalError,
            Iterations = _settings.MaxIterations
        });
        await HomeScrewsAsync(ct);
    }

    // ── Bands (alg2) ──────────────────────────────────────────────────────────

    /// <summary>
    /// One axis's state for a single outer iteration: which band its iteration-start reading
    /// fell in, the level it must get below, and whether it is finished.
    /// </summary>
    /// <remarks>
    /// Bands over ascending <paramref name="levels"/> (arcmin): band 1 is below levels[0] — the
    /// converged band; band k (2..N) spans [levels[k-2], levels[k-1]); band N+1 is everything
    /// above the top level and is unbounded. An axis in band k must reach below levels[k-2],
    /// which is <see cref="Target"/> — the same expression for the top band, whose target is the
    /// top level itself.
    /// </remarks>
    private sealed class AxisState
    {
        private AxisState(string name, string dir, int band, double target, double[] levels)
        {
            Name = name; Dir = dir; Band = band; Target = target; Levels = levels;
        }

        public string   Name      { get; }
        public double[] Levels    { get; }
        public string   Dir       { get; set; }
        public int      Band      { get; }
        public double   Target    { get; }
        public bool     Done      { get; set; }
        public bool     Converged { get; set; }

        public static AxisState For(string name, double error, string dir, double[] levels)
        {
            int band = BandOf(error, levels);
            var a = new AxisState(name, dir, band, band >= 2 ? levels[band - 2] : 0.0, levels)
            {
                Converged = band == 1,
            };
            a.Done = a.Converged;
            return a;
        }

        public static int BandOf(double error, double[] levels)
        {
            for (int i = 0; i < levels.Length; i++)
                if (error < levels[i]) return i + 1;
            return levels.Length + 1;
        }

        /// <summary>
        /// Rule 8's threshold — the level below this axis's target. Landing under it means a
        /// whole band was skipped, which is either a bad reading or a badly wrong coefficient,
        /// so it must not be allowed to grant convergence. Null in band 2, where the target is
        /// already the lowest level and a skip is impossible.
        /// </summary>
        public double? SkipThreshold => Band >= 3 ? Levels[Band - 3] : (double?)null;

        public string Describe()
            => Converged
                ? $"{Name} converged at start"
                : $"{Name} band {Band} → target {Dms.Format(Target)}";
    }

    /// <summary>
    /// Applies alg2 rules 5, 6, 8 and 9 to one axis's correction, setting Done/Converged and
    /// logging which rule fired. Order matters: a sign change or an upward crossing is judged
    /// before a downward one, and a skipped band before the target itself.
    /// </summary>
    private void ClassifyAxis(AxisState a, double beforeError, string beforeDir,
                              double afterError, string afterDir, long steps, string label)
    {
        // A converged axis stays converged only while it reads in band 1. The axes are not square:
        // on 2026-10-18 AZ converged at the Iter-3 start (19.9"), two ALT pushes alone took it to
        // 36.9", and the loop reported "Converged" at 41.8". It is not corrected again in this
        // iteration — the next one re-measures it fresh.
        if (a.Converged)
        {
            if (AxisState.BandOf(afterError, a.Levels) > 1)
            {
                a.Converged = false;
                StatusChanged?.Invoke(
                    $"{label}: {a.Name} {Dms.Format(afterError)} left the converged band (≥ {Dms.Format(a.Levels[0])}) " +
                    "while the other axis moved — not converged, re-measuring.");
            }
            return;
        }

        if (a.Done || steps <= 0) return;   // an axis nobody moved cannot have crossed anything

        if (beforeDir != afterDir)
        {
            a.Done = true;
            StatusChanged?.Invoke(
                $"{label}: {a.Name} changed sign ({beforeDir}→{afterDir}) at {Dms.Format(afterError)} — " +
                "done for this iteration, re-measuring.");
            return;
        }

        if (AxisState.BandOf(afterError, a.Levels) > a.Band)
        {
            a.Done = true;
            StatusChanged?.Invoke(
                $"{label}: {a.Name} got worse ({Dms.Format(beforeError)} → {Dms.Format(afterError)}), " +
                "crossing a level upward — done for this iteration, re-measuring.");
            return;
        }

        if (a.SkipThreshold is double skip && afterError < skip)
        {
            a.Done = true;
            StatusChanged?.Invoke(
                $"{label}: {a.Name} {Dms.Format(afterError)} cleared its target {Dms.Format(a.Target)} but skipped " +
                $"the level below it ({Dms.Format(skip)}) — not converged, re-measuring.");
            return;
        }

        if (afterError < a.Target)
        {
            a.Done      = true;
            a.Converged = a.Band == 2;
            StatusChanged?.Invoke(a.Converged
                ? $"{label}: {a.Name} {Dms.Format(afterError)} is below the lowest level ({Dms.Format(a.Target)}) — converged."
                : $"{label}: {a.Name} {Dms.Format(afterError)} crossed {Dms.Format(a.Target)} — done for this iteration.");
        }
    }

    // ── Step computation ──────────────────────────────────────────────────────

    private long ComputeSteps(double errorArcmin, double? coeff, long maxSteps)
    {
        // Floor before probe, deliberately. The old order probed any axis with an unknown
        // coefficient however well aligned it already was: on 2026-09-15 ALT sat at 0' 9.2"
        // and a 15000-step probe drove it to 38' 56.7", costing that run and most of the next.
        if (errorArcmin < _settings.FloorArcmin) return 0;
        if (coeff is null) return _settings.ProbeSteps;
        var raw = (long)(errorArcmin * coeff.Value * _settings.AggressivenessPercent / 100.0);
        if (raw > maxSteps)
            StatusChanged?.Invoke($"Step cap: {raw:N0} → {maxSteps:N0}  (coeff={coeff.Value:F0}, error={errorArcmin:F2}', aggr={_settings.AggressivenessPercent}%)");
        return Math.Clamp(raw, 1L, maxSteps);
    }

    /// <summary>
    /// AZ steps for an error: the take-up plus the slope times the share of the error this
    /// correction goes after. Aggressiveness scales the movement, not the take-up — the take-up is
    /// spent before anything moves, however little is asked for. After a clean push in this
    /// iteration the take-up is the smaller of the model's and what that push needed (see _azCarry).
    /// </summary>
    private long ComputeAzSteps(double errorArcmin)
    {
        if (errorArcmin < _settings.FloorArcmin) return 0;   // floor before probe — see ComputeSteps
        if (_azModel is null)
        {
            _lastAzPlan = null;
            return _settings.ProbeSteps;
        }
        double aim = errorArcmin * _settings.AggressivenessPercent / 100.0;
        long   raw;
        _lastAzPlan = new AzPlan(_azModel.TakeUpSteps, _azModel.StepsPerArcmin, aim, "model");
        if (_azCarry is { } c && c.TakeUp < _azModel.TakeUpSteps)
        {
            _lastAzPlan = new AzPlan(c.TakeUp, _azModel.StepsPerArcmin, aim, "carried");
            raw = Math.Max(MinCarriedAzSteps, (long)Math.Round(c.TakeUp + _azModel.StepsPerArcmin * aim));
            StatusChanged?.Invoke(
                $"AZ take-up {_azModel.TakeUpSteps:F0} → {c.TakeUp:F0}st: the last push moved {c.Moved:F2}' " +
                $"for {c.Steps}st (model {c.Expected:F2}') — {raw}st for {aim:F2}'.");
        }
        else
            raw = _azModel.StepsFor(aim);
        if (raw > _settings.MaxSteps)
            StatusChanged?.Invoke($"Step cap: {raw:N0} → {_settings.MaxSteps:N0}  (AZ {_azModel.Describe()}, error={errorArcmin:F2}', aggr={_settings.AggressivenessPercent}%)");
        return Math.Clamp(raw, 1L, _settings.MaxSteps);
    }

    /// <summary>
    /// The AZ model the loop starts from: the fit over <see cref="CalibrationStore.AzMoves"/>, else
    /// the legacy ratio median in <see cref="CalibrationStore.CoeffSamplesAz"/>, else null (probe).
    /// Public so the dockable shows exactly what the loop will use.
    /// </summary>
    public static AzMotionModel? CurrentAzModel(PluginSettings settings)
    {
        var cal = settings.Calibration;
        if (AzMotionModel.Fit(cal.AzMoves, settings.FloorArcmin) is { } fitted) return fitted;
        return cal.CoeffSamplesAz.Count > 0
            ? new AzMotionModel(0, Median(cal.CoeffSamplesAz), $"legacy ratio, n={cal.CoeffSamplesAz.Count}")
            : null;
    }

    // Same direction:    moved = before − after  (normal reduction; negative if the error grew)
    // Direction flipped: moved = before + after  (zero-crossing; simple subtraction gives a
    //                    spuriously small value and inflates the coefficient 4–10×)
    private static double Progress(double before, string beforeDir, double after, string afterDir)
        => beforeDir != afterDir ? before + after : before - after;

    /// <summary>
    /// Adds one AZ move to the (steps, moved) buffer and refits — unless it was a reversal, a move
    /// still taking up a reversal's play, a push that began with the retract screw on the rod, or a
    /// push planned from a carried take-up.
    /// </summary>
    /// <remarks>
    /// The firmware counts steps from rod contact, but on a reversal the mount still does not move
    /// until play past the contact sensor is taken up. That extra loss ranged −500…15,000 steps
    /// over the logged history — it depends on how the screws were loaded before, so it is neither
    /// learned nor compensated; the closed loop keeps correcting through it. Such moves would drag
    /// the take-up far off, so they are left out: the reversal itself (the push screw had to
    /// approach), and every same-direction move after it until AZ responds.
    /// <para>A reversal is the firmware's pushTouch=0, or a change of direction from the previous
    /// AZ push — this run's, or for its first push the last one before it. pushTouch alone misses
    /// the case where both screws sit on the rod, which is every first push after HOME AZ.</para>
    /// </remarks>
    private string LearnAz(TppaResult before, TppaResult current, long azSteps, string dir, bool? pushWasTouching)
    {
        if (azSteps <= 0) return "no AZ move";
        double moved = Progress(before.AzimuthError, before.AzDirection, current.AzimuthError, current.AzDirection);

        string? lastDir   = _lastAzDir;
        bool    earlierRun = _lastAzDirFromEarlierRun;
        _lastAzDir               = dir;
        _lastAzDirFromEarlierRun = false;
        _azCarry   = null;   // only a clean sample below sets it again

        if (pushWasTouching == false)
        {
            _azInReversalPlay = true;
            StatusChanged?.Invoke(
                $"AZ reversal: the push screw had to reach the rod — {azSteps}st moved {moved:+0.00;-0.00}', " +
                "not learned (reversal play is not a constant).");
            return "reversal (push screw approached)";
        }
        if (lastDir is not null && lastDir != dir)
        {
            _azInReversalPlay = true;
            StatusChanged?.Invoke(
                $"AZ reversal: {lastDir}→{dir} with the push screw already touching (both screws on the rod" +
                (earlierRun ? $"; {lastDir} was the last push before this run" : "") + ") — " +
                $"{azSteps}st moved {moved:+0.00;-0.00}', not learned (reversal play is not a constant).");
            return earlierRun ? "reversal (against the previous run)" : "reversal (both screws on the rod)";
        }
        if (_azInReversalPlay)
        {
            double expected  = _azModel?.ExpectedMove(azSteps) ?? 0;
            bool   responded = moved >= Math.Max(0.5 * expected, ReversalResponseArcmin);
            if (responded) _azInReversalPlay = false;
            StatusChanged?.Invoke(
                $"AZ reversal play: {azSteps}st moved {moved:+0.00;-0.00}' (expected {expected:F2}') — " +
                (responded ? "AZ responded, play taken up" : "still taking up play") + ", not learned.");
            return responded ? "reversal play, responded" : "reversal play";
        }

        // The retract screw was still on the rod when the push began (firmware 1.2 cleared it first,
        // after HOME AZ or when the rod crept back onto it): the rod sat between both screws and the
        // response is anyone's guess — 2026-10-15/17 such pushes ran 0.62×, 0.48×, 0.53×, 1.58× of
        // the model. Neither a sample nor a carry.
        if (_arduino.LastAzTrace.ClearSteps is > 0 and var clear)
        {
            StatusChanged?.Invoke(
                $"AZ: the retract screw was on the rod ({clear}st to clear) — {azSteps}st moved " +
                $"{moved:+0.00;-0.00}', not learned.");
            return "retract screw touching";
        }

        // Against the model this push was planned with, before the refit below takes it in.
        if (_azModel is { } planned)
            _azCarry = new AzCarry(azSteps - planned.StepsPerArcmin * moved, azSteps, moved, planned.ExpectedMove(azSteps));

        // A carried push is planned from the motion the push before it released, so against the
        // model it runs long by design. Learned, those pushes pulled the take-up 522 → 0 over
        // 2026-10-16/17 (396 st moved 1.35', 323 st moved 1.40'…). It still sets the carry above.
        if (_lastAzPlan?.Source == "carried")
        {
            StatusChanged?.Invoke(
                $"AZ carried push: {azSteps}st moved {moved:+0.00;-0.00}' — not learned (planned from the " +
                "last push's take-up, not the model's).");
            return "carried, not learned";
        }

        _azMoves.Add(new AzMoveSample(azSteps, Math.Round(moved, 4)));
        if (_azMoves.Count > AzMotionModel.MaxSamples) _azMoves.RemoveAt(0);
        _azModel = AzMotionModel.Fit(_azMoves, _settings.FloorArcmin) ?? _azModel;

        StatusChanged?.Invoke(
            $"AZ model: {azSteps}st moved {moved:+0.00;-0.00}' → {_azModel?.Describe() ?? "none yet"}");

        _settings.Calibration.AzMoves.Clear();
        _settings.Calibration.AzMoves.AddRange(_azMoves);
        _settings.Calibration.Save();
        return "learned";
    }

    // A reversal counts as over once AZ moves at least this much — above the in-cycle noise, even
    // when the steps barely exceed the take-up and the model expects almost nothing.
    private const double ReversalResponseArcmin = 0.1;

    // ── Coefficient update (ALT: median over a 20-sample buffer, outlier-clamped) ──

    /// <param name="inDeadTravel">
    /// The move reversed ALT, or continued a reversal ALT has not yet responded to. Part of its
    /// steps went into backlash, so steps/moved overstates the coefficient — 2026-08-31 logged a
    /// 2107 st/' sample on the same move that measured 1719st of dead travel, against a buffer
    /// median of 1251 (project memory, pending item 7). The backlash learner measures that move
    /// with the coefficient; it cannot also be a coefficient sample.
    /// </param>
    private void UpdateCoefficients(TppaResult before, TppaResult current, long altSteps, bool inDeadTravel)
    {
        if (altSteps <= 0) return;
        double altMoved = Progress(before.AltitudeError, before.AltDirection, current.AltitudeError, current.AltDirection);

        if (inDeadTravel)
            StatusChanged?.Invoke(
                $"Coeff ALT: {altSteps}st moved {altMoved:F2}' through reversal dead travel — not sampled");
        else if (Math.Abs(altMoved) < _settings.FloorArcmin)
            StatusChanged?.Invoke(
                $"Coeff ALT: moved {altMoved:F2}' < {_settings.FloorArcmin:F2}' floor — update skipped");
        else
            TryAddCoeffSample("ALT", altSteps / Math.Abs(altMoved),
                              _coeffSamplesAlt, ref _stepsPerArcminAlt, ref _rejectStreakAlt);

        _settings.Calibration.CoeffSamplesAlt.Clear();
        _settings.Calibration.CoeffSamplesAlt.AddRange(_coeffSamplesAlt);
        _settings.Calibration.Save();
    }

    private static void AddSample(List<double> samples, double value)
    {
        samples.Add(value);
        if (samples.Count > MaxSamples)
            samples.RemoveAt(0);
    }

    /// <summary>
    /// Adds a coefficient sample unless it is implausibly far from the current estimate,
    /// and refreshes that estimate from the buffer median.
    /// </summary>
    private void TryAddCoeffSample(string axis, double c, List<double> samples,
                                   ref double? active, ref int rejectStreak)
    {
        if (active is not null && active.Value > 0 && samples.Count > 0)
        {
            double ratio = c / active.Value;
            if (ratio < CoeffRejectLow || ratio > CoeffRejectHigh)
            {
                rejectStreak++;
                if (rejectStreak < CoeffMaxConsecutiveRejects)
                {
                    StatusChanged?.Invoke(
                        $"Coeff {axis}: sample {c:F0} is {ratio:F1}x the current {active.Value:F0} — " +
                        $"rejected as an outlier ({rejectStreak}/{CoeffMaxConsecutiveRejects} in a row)");
                    return;
                }
                StatusChanged?.Invoke(
                    $"Coeff {axis}: sample {c:F0} is {ratio:F1}x the current {active.Value:F0}, but that is " +
                    $"{CoeffMaxConsecutiveRejects} rejections in a row — accepting it, the mechanism may have changed");
            }
        }

        rejectStreak = 0;
        AddSample(samples, c);
        active = Median(samples);
        StatusChanged?.Invoke($"Coeff {axis}: sample {c:F0} → median {active:F0} (n={samples.Count})");
    }

    /// <summary>
    /// Active coefficient for a sample buffer: the MEDIAN, not the mean.
    /// <para>
    /// c = steps / |moved| divides by a plate-solve quantity carrying a roughly constant
    /// *absolute* noise floor, so small moves yield proportionally noisier samples and the
    /// distribution has a long right tail. Across all 15 logged real-sky sessions the mean
    /// exceeded the median in every single one (pooled AZ 1871 vs 1468, ALT 880 vs 600;
    /// worst session 2147 vs 1076) — i.e. the loop was systematically over-estimating
    /// steps-per-arcmin and therefore under-correcting. The median ignores the tail.
    /// </para>
    /// </summary>
    public static double Median(IReadOnlyList<double> samples)
    {
        var sorted = samples.OrderBy(v => v).ToArray();
        int n = sorted.Length, mid = n / 2;
        return n % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    // ── ALT backlash detection ────────────────────────────────────────────────
    // AZ has no backlash — MOVE AZ L/R always starts from physical rod contact.
    // ALT backlash is detected by comparing expected vs actual error reduction
    // on direction reversals, then sent to firmware via SET BACKLASH Z.

    /// <summary>
    /// Learns the ALT screw's TOTAL dead travel from reversals and keeps the firmware's
    /// SET BACKLASH Z compensation at the median of those totals.
    /// </summary>
    /// <remarks>
    /// <para><b>What a reversal measures.</b> On a reversal the firmware adds its current
    /// compensation C to the commanded steps (motors.cpp motorsMove). Dead travel C did not cover
    /// eats part of the commanded steps: residual = steps − progress × coeff. The total dead travel
    /// is therefore C + residual. Until 2026-09-10 the residual alone was averaged together with
    /// earlier totals, which pulled the compensation DOWN each time it was exercised — the better C
    /// got, the smaller the residual, the lower the next C (1719 → 1001 → 743 on nights that showed
    /// ~4,100 steps of real dead travel; item 3).</para>
    /// <para><b>Episodes.</b> Dead travel longer than one move is eaten over several consecutive
    /// same-direction moves (four iterations on 2026-09-08), so residuals are summed from the
    /// reversal until ALT responds (progress ≥ half the expected movement) and only then become one
    /// sample. An episode that reverses again, or gets no response within
    /// <see cref="MaxEpisodeMoves"/> moves, is only a lower bound and is abandoned, not sampled.</para>
    /// <para><b>Progress is signed.</b> Shrinking error counts positive, crossing zero counts
    /// before + after, and a GROWING error counts negative. The old |before − after| counted a
    /// growing error as movement and under-reported the dead travel.</para>
    /// <para>The coefficient is the one the steps were computed from, not the one this same move
    /// just updated — otherwise the move's own contaminated sample (item 7) leaks into its residual.</para>
    /// </remarks>
    private async Task UpdateAltBacklashAsync(
        TppaResult before, TppaResult current, long altSteps, string altDir,
        bool reversal, long compensationSteps, double? coeffUsed, CancellationToken ct)
    {
        if (altSteps <= 0) return;   // ALT not driven this step — nothing to learn

        if (reversal)
        {
            if (_altEpisode is not null)
                StatusChanged?.Invoke(
                    $"ALT backlash: reversed again before ALT responded — abandoning the {_altEpisode.Dir} episode " +
                    $"(dead travel ≥ {_altEpisode.CompensationSteps + _altEpisode.ResidualSteps:F0}st, not sampled).");
            _altEpisode = new AltDeadTravelEpisode(altDir, compensationSteps);
        }
        if (_altEpisode is null || _altEpisode.Dir != altDir) return;   // ordinary move, no dead travel pending

        if (_fwBacklashZ is null || coeffUsed is null)
        {
            StatusChanged?.Invoke("ALT backlash: firmware compensation or ALT coefficient unknown — reversal not measured.");
            _altEpisode = null;
            return;
        }

        bool   crossed   = before.AltDirection != current.AltDirection;
        double progress  = crossed ? before.AltitudeError + current.AltitudeError
                                   : before.AltitudeError - current.AltitudeError;   // negative = error grew
        var ep = _altEpisode;
        double expected  = altSteps / coeffUsed.Value;
        // Lower bound: total dead travel cannot go below zero, so the residual may take back all the
        // compensation and the residuals so far — not just this move's own steps. The old −altSteps
        // bound let an overshooting reversal lower the estimate by at most one move's steps: all 4
        // reversals of 2026-09-25…28 overshot and changed sign, while the clamped learner only crept
        // 3774 → 3524 against an unclamped ~2760–3350.
        double residual  = Math.Clamp(altSteps - progress * coeffUsed.Value,
                                      -(ep.CompensationSteps + ep.ResidualSteps), altSteps);
        bool   responded = progress >= 0.5 * expected;

        ep.Moves++;
        ep.CommandedSteps += altSteps;
        ep.ResidualSteps  += residual;

        StatusChanged?.Invoke(
            $"ALT backlash {ep.Dir} move {ep.Moves}: {altSteps}st" +
            (ep.Moves == 1 ? $" + firmware compensation {ep.CompensationSteps}st" : "") +
            $", expected {expected:F2}' moved {progress:+0.00;-0.00}' → residual {residual:F0}st " +
            $"(episode {ep.ResidualSteps:F0}st){(responded ? " — ALT responded" : " — still in dead travel")}");

        if (!responded)
        {
            if (ep.Moves >= MaxEpisodeMoves)
            {
                StatusChanged?.Invoke(
                    $"ALT backlash: no response after {ep.Moves} moves ({ep.CommandedSteps}st) — abandoning the episode " +
                    $"(dead travel ≥ {ep.CompensationSteps + ep.ResidualSteps:F0}st, not sampled).");
                _altEpisode = null;
            }
            return;
        }
        _altEpisode = null;

        double total = Math.Clamp(ep.CompensationSteps + ep.ResidualSteps, 0, MaxBacklashSteps);
        AddSample(_backlashTotalStepsAlt, total);
        _settings.Calibration.BacklashTotalStepsAlt.Clear();
        _settings.Calibration.BacklashTotalStepsAlt.AddRange(_backlashTotalStepsAlt);
        _settings.Calibration.Save();

        long newCompensation = (long)Math.Round(Median(_backlashTotalStepsAlt));
        StatusChanged?.Invoke(
            $"ALT backlash sample {_backlashTotalStepsAlt.Count}: dead travel {total:F0}st = compensation " +
            $"{ep.CompensationSteps}st + residual {ep.ResidualSteps:F0}st over {ep.Moves} move(s) → median {newCompensation}st");

        if (newCompensation == _fwBacklashZ) return;
        try
        {
            await _arduino.SendAsync($"SET BACKLASH Z {newCompensation}", ct);
            StatusChanged?.Invoke($"ALT backlash updated {_fwBacklashZ}st → {newCompensation}st");
            _fwBacklashZ = newCompensation;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusChanged?.Invoke($"ALT backlash update failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Reads the firmware's ALT backlash state: <c>GET BACKLASH</c> → <c>X:0|Y:0|Z:743|ZDIR:+1|ALTDIR:UP</c>.
    /// ALTDIR is what the firmware will judge this run's first ALT move against. Firmware 1.1 keeps
    /// it in EEPROM, so it survives the reboot on every connect and STOP. Older firmware sends no
    /// ALTDIR; the first move's compensation is then unknowable and backlash learning stays off.
    /// </summary>
    private async Task ReadFirmwareAltStateAsync(CancellationToken ct)
    {
        _fwBacklashZ     = null;
        _fwAltDir        = null;
        _fwReportsAltDir = false;
        try
        {
            var reply = await _arduino.SendAsync("GET BACKLASH", ct);
            foreach (var part in reply.Split('|'))
            {
                var kv = part.Split(':');
                if (kv.Length != 2) continue;
                string key = kv[0].Trim(), val = kv[1].Trim();
                if (key == "Z" && long.TryParse(val, out var z))
                    _fwBacklashZ = z;
                else if (key == "ALTDIR")
                {
                    _fwReportsAltDir = true;
                    _fwAltDir        = val is "UP" or "DOWN" ? val : null;   // NONE = nothing remembered yet
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            StatusChanged?.Invoke($"ALT backlash: GET BACKLASH failed ({ex.Message}) — backlash learning off this run.");
            _fwBacklashZ = null;
            _fwReportsAltDir = false;
            return;
        }

        if (_fwBacklashZ is null || !_fwReportsAltDir)
        {
            StatusChanged?.Invoke(
                "ALT backlash: firmware does not report its last ALT direction (needs firmware 1.1) — " +
                "backlash learning off this run.");
            _fwReportsAltDir = false;
            return;
        }
        Diagnostic?.Invoke($"ALT backlash: firmware compensation {_fwBacklashZ}st, last ALT direction {_fwAltDir ?? "none"}");
    }

    private void DiscardLegacyBacklashSamples()
    {
        var legacy = _settings.Calibration.BacklashStepSamplesAlt;
        if (legacy.Count == 0) return;
        StatusChanged?.Invoke(
            $"ALT backlash: discarding {legacy.Count} old samples [{string.Join(", ", legacy.Select(v => v.ToString("F0")))}] — " +
            "they mixed totals with post-compensation residuals (item 3). Relearning totals from the next reversal.");
        legacy.Clear();
        _settings.Calibration.Save();
    }

    private sealed class AltDeadTravelEpisode
    {
        public AltDeadTravelEpisode(string dir, long compensationSteps)
        {
            Dir               = dir;
            CompensationSteps = compensationSteps;
        }

        public string Dir               { get; }
        public long   CompensationSteps { get; }   // firmware compensation added to the reversal move
        public double ResidualSteps     { get; set; }
        public long   CommandedSteps    { get; set; }
        public int    Moves             { get; set; }
    }

    // ── Single measurement ────────────────────────────────────────────────────

    /// <summary>
    /// Runs one TPPA wait under <see cref="PluginSettings.TpaaTimeoutSeconds"/> (≤ 0 = no limit).
    /// A clouded-out run otherwise waits forever — 2026-09-15 sat 7 min on 166 failed solves until
    /// stopped by hand, and a sequencer run has no one to press Stop (project memory, item 17).
    /// The deadline firing is turned into a <see cref="TimeoutException"/>, so it ends the run as an
    /// Error rather than masquerading as the user cancelling.
    /// </summary>
    private async Task<T> WithTppaTimeout<T>(string what, Func<CancellationToken, Task<T>> wait, CancellationToken ct)
    {
        int seconds = _settings.TpaaTimeoutSeconds;
        if (seconds <= 0) return await wait(ct);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            return await wait(deadline.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"TPPA timeout: {what} did not complete within {seconds} s (clouded out?)");
        }
    }

    /// <summary>
    /// Reads <see cref="ITppaClient.Messages"/> until the next successful alignment result and
    /// returns it. Used for the iteration-start measurement, right after TPPA was (re)started.
    /// </summary>
    /// <remarks>
    /// The message channel is buffered and TPPA publishes every ~2 s whether or not anyone reads,
    /// so a result received before <paramref name="restartAt"/> belongs to the previous TPPA
    /// session and is discarded — the same timestamp gate <see cref="MeasureAfterMoveAsync"/>
    /// applies against DONE. Under alg2 this reading alone can grant convergence (rule 6), so a
    /// stale low one would end the run (project memory, pending item 16).
    /// </remarks>
    private async Task<TppaResult> MeasureAsync(string label, DateTime restartAt, CancellationToken ct)
    {
        await foreach (var msg in _tppa.Messages.WithCancellation(ct))
        {
            if (msg is not TppaAlignmentResponse { StatusCode: 200 } r) continue;

            if (r.ReceivedAt < restartAt)
            {
                Diagnostic?.Invoke(
                    $"[iter-start {label}] DISCARD result rx {r.ReceivedAt:HH:mm:ss.fff} " +
                    $"(before restart {restartAt:HH:mm:ss.fff}): {Signed(r)}");
                continue;
            }
            return TppaResult.From(r);
        }

        throw new InvalidOperationException("TPPA stream closed before a successful alignment result arrived.");
    }

    /// <summary>
    /// Reads the TPPA result that measures a correction, discarding the ones that cannot.
    /// </summary>
    /// <remarks>
    /// TPPA runs continuously and starts its next exposure within ~1 ms of publishing each
    /// result, and the loop fires every MOVE off such a result — so the exposure that follows is
    /// taken while the motors run. For any move shorter than one TPPA cycle (~2 s) its result
    /// arrives after DONE, where draining the queue cannot catch it. Against NINA's millisecond
    /// log (211 corrections, 2026-07-06 to 09-10) 57 in-cycle reads were certain overlaps, and they
    /// reported a median ~7 % of the real movement (project memory, pending item 15).
    /// <para>
    /// TEMPORARY workaround: discard results received before DONE, then skip the first
    /// <see cref="PluginSettings.PostMoveResultsToSkip"/> received after it; the next one's
    /// exposure began after a post-DONE publish and cannot overlap the move. The skip is waived
    /// once a plate solve has failed after DONE: TPPA re-exposes after a failure, so the next
    /// result already began after the move (2026-09-28, from 38 logged corrections). Every discarded,
    /// skipped and accepted result is logged with its arrival relative to DONE, and the summary
    /// line carries the skipped→accepted difference — the size of what the skip removed — so the
    /// workaround can be judged from the session logs.
    /// </para>
    /// </remarks>
    private async Task<TppaResult> MeasureAfterMoveAsync(
        string label, TppaResult trigger, DateTime moveSentAt, DateTime moveDoneAt, CancellationToken ct)
    {
        int    skipTarget   = Math.Max(0, _settings.PostMoveResultsToSkip);
        int    settleTarget = Math.Max(0, _settings.PostMoveSettleReads);
        int    settled      = 0;
        TppaAlignmentResponse? accepted = null;
        string tag        = $"[post-move {label}]";
        double moveSecs   = (moveDoneAt - moveSentAt).TotalSeconds;

        Diagnostic?.Invoke(
            $"{tag} trigger rx {trigger.ReceivedAt:HH:mm:ss.fff}  MOVE sent {moveSentAt:HH:mm:ss.fff}  " +
            $"DONE {moveDoneAt:HH:mm:ss.fff} (move {moveSecs:F3} s)  skip {skipTarget}");

        int    preDone = 0, skipped = 0, failures = 0;
        bool   lastWasFail  = false;
        double lastProgress = 0;
        TppaAlignmentResponse? firstSkipped = null;

        await foreach (var msg in _tppa.Messages.WithCancellation(ct))
        {
            string at = SinceDone(msg.ReceivedAt, moveDoneAt);

            if (msg is TppaProgressResponse p)
            {
                // One count per retry cycle (TPPA sends ~10 countdown ticks per failed solve).
                bool fail = p.Status.Contains("fail", StringComparison.OrdinalIgnoreCase);
                if (fail && p.ReceivedAt >= moveDoneAt && (!lastWasFail || p.Progress < lastProgress))
                {
                    failures++;
                    Diagnostic?.Invoke($"{tag} plate solve failed, rx {at}");
                }
                lastWasFail  = fail;
                lastProgress = p.Progress;
                continue;
            }
            if (msg is not TppaAlignmentResponse { StatusCode: 200 } r) continue;
            lastWasFail = false;

            if (accepted is not null)
            {
                // Settle reads: is the mount still moving after the motors stopped? The last one
                // becomes the reading — it is the latest the loop has.
                settled++;
                Diagnostic?.Invoke(
                    $"{tag} SETTLE {settled}/{settleTarget} rx {at}: {Signed(r)}  " +
                    $"ΔAZ {r.AzimuthError - accepted.AzimuthError:+0.000;-0.000}' " +
                    $"ΔALT {r.AltitudeError - accepted.AltitudeError:+0.000;-0.000}' since ACCEPT");
                if (settled < settleTarget) continue;
                return TppaResult.From(r);
            }

            if (r.ReceivedAt < moveDoneAt)
            {
                preDone++;
                Diagnostic?.Invoke($"{tag} DISCARD result rx {at} (before DONE): {Signed(r)}");
                continue;
            }
            if (skipped < skipTarget && failures > 0)
            {
                // A solve failed after DONE, so TPPA's next exposure started after the move ended —
                // this result cannot overlap it. Over 38 corrections 2026-09-25…28 the skip removed
                // ≤0.08' every time this held (16 of 16), and once waited 88 s for nothing.
                Diagnostic?.Invoke(
                    $"{tag} NOT skipped — a solve failed after DONE, so this exposure began after the move: {Signed(r)}");
                skipTarget = skipped;
            }
            if (skipped < skipTarget)
            {
                skipped++;
                firstSkipped ??= r;
                Diagnostic?.Invoke(
                    $"{tag} SKIP {skipped}/{skipTarget} result rx {at} — exposure likely overlapped the move, NOT used: {Signed(r)}");
                continue;
            }

            Diagnostic?.Invoke($"{tag} ACCEPT result rx {at}: {Signed(r)}");
            string delta = firstSkipped is null ? "" :
                $"  skipped→accepted ΔAZ {r.AzimuthError - firstSkipped.AzimuthError:+0.00;-0.00}' " +
                $"ΔALT {r.AltitudeError - firstSkipped.AltitudeError:+0.00;-0.00}'";
            Diagnostic?.Invoke(
                $"{tag} summary: move {moveSecs:F3} s  discarded-before-DONE {preDone}  " +
                $"solve-failures-after-DONE {failures}  skipped {skipped}  accepted {at}{delta}");
            if (settleTarget == 0) return TppaResult.From(r);
            accepted = r;
        }

        throw new InvalidOperationException("TPPA stream closed before a successful alignment result arrived.");
    }

    private static string SinceDone(DateTime t, DateTime done)
    {
        double s = (t - done).TotalSeconds;
        return $"{t:HH:mm:ss.fff} (DONE{(s < 0 ? "-" : "+")}{Math.Abs(s):F3} s)";
    }

    private static string Signed(TppaAlignmentResponse r)
        => $"AZ {r.AzimuthError:+0.00;-0.00}'  ALT {r.AltitudeError:+0.00;-0.00}'";

    // ── Per-push data lines (2026-10-13) ──────────────────────────────────────

    // Signed arcmin, + = L / DOWN — the sign TPPA reports.
    private static double SignedAz(TppaResult r)  => r.AzDirection  == "L"    ? r.AzimuthError  : -r.AzimuthError;
    private static double SignedAlt(TppaResult r) => r.AltDirection == "DOWN" ? r.AltitudeError : -r.AltitudeError;

    /// <summary>
    /// One line per correction with every figure the analysis of consecutive pushes and reversals
    /// needs, so it never has to be reassembled from scattered lines: the plan (take-up, slope, aim,
    /// expected move), the firmware trace (pushTouch, approach/clear steps, screw positions — 1.2+),
    /// both readings and the movement, ALT alongside, and how LearnAz classed the move.
    /// </summary>
    private void LogPush(string label, bool beforeIsFresh, TppaResult before, TppaResult current,
                         long azSteps, string azDir, AzPlan? plan, string azClass, long altSteps, string altDir)
    {
        double moved    = Progress(before.AzimuthError, before.AzDirection, current.AzimuthError, current.AzDirection);
        string planText = "probe";
        if (plan is { } p)
        {
            double expected = Math.Max(0, azSteps - p.TakeUp) / p.Slope;
            string ratio    = expected > 0 ? $" = {moved / expected:F2}×" : "";
            planText = $"take-up {p.TakeUp:F0} ({p.Source}) + {p.Slope:F1}×{p.Aim:F2}' → expect {expected:F2}', " +
                       $"moved {moved:+0.00;-0.00}'{ratio}";
        }
        string touch = _arduino.LastAzPushWasTouching switch { true => "1", false => "0", null => "-" };
        Diagnostic?.Invoke(
            $"[push {label}] AZ {azDir} {azSteps}st  pushTouch={touch}  {_arduino.LastAzTrace.Describe()}  |  " +
            $"AZ {SignedAz(before):+0.000;-0.000}' ({(beforeIsFresh ? "fresh" : "in-cycle")}) → {SignedAz(current):+0.000;-0.000}'  " +
            $"{(azSteps > 0 ? planText : "no AZ move")}  |  " +
            $"ALT {altDir} {altSteps}st {SignedAlt(before):+0.000;-0.000}' → {SignedAlt(current):+0.000;-0.000}'  |  {azClass}");
    }

    /// <summary>
    /// How far the fresh 3-point read moved from the last in-cycle read of the previous iteration,
    /// with nothing commanded in between — the TPPA restart's slews are the only disturbance.
    /// Positive = further in the last AZ push's direction.
    /// </summary>
    private void LogRestartJump(int iteration, TppaResult lastInCycle, TppaResult fresh)
    {
        double dAz   = SignedAz(lastInCycle) - SignedAz(fresh);          // + = moved L
        double dAlt  = SignedAlt(lastInCycle) - SignedAlt(fresh);
        string along = _lastAzDir is null ? "" :
            $", {(_lastAzDir == "L" ? dAz : -dAz):+0.000;-0.000}' in the last push's direction ({_lastAzDir})";
        Diagnostic?.Invoke(
            $"[restart Iter {iteration}] AZ {SignedAz(lastInCycle):+0.000;-0.000}' → {SignedAz(fresh):+0.000;-0.000}'" +
            $"{along}  ·  ALT {SignedAlt(lastInCycle):+0.000;-0.000}' → {SignedAlt(fresh):+0.000;-0.000}' " +
            $"(Δ {dAlt:+0.000;-0.000}')");
    }

    // ── Measurement logging ───────────────────────────────────────────────────

    /// <summary>
    /// Writes one reading to the session log and publishes it as <see cref="MeasurementReceived"/>.
    /// Both measurement sites (the iteration-start 3-point measure and the in-cycle read after a
    /// correction) route through here, so the event and the log can never disagree.
    /// </summary>
    private void LogMeasurement(string label, TppaResult r, int iteration, bool isIterationStart)
    {
        StatusChanged?.Invoke(
            $"[{label}]  AZ {Dms.Format(r.AzimuthError)} {r.AzDirection}  " +
            $"ALT {Dms.Format(r.AltitudeError)} {r.AltDirection}  " +
            $"Total {Dms.Format(r.TotalError)}");

        MeasurementReceived?.Invoke(new MeasurementInfo(
            label, r.AzimuthError, r.AltitudeError, r.TotalError, r.AzDirection, r.AltDirection,
            iteration, isIterationStart));
    }

    // ── Post-PA homing ────────────────────────────────────────────────────────

    /// <summary>
    /// After convergence: drive both AZ screws to rod contact simultaneously
    /// (HOME AZ command) so the rod is clamped from both sides and the mount
    /// is mechanically stable. Travel limit = firmware's max_approach_steps.
    /// </summary>
    public async Task HomeScrewsAsync(CancellationToken ct)
    {
        StatusChanged?.Invoke("Homing screws to contact…");
        PhaseChanged?.Invoke(new("HomeAZ", "", "", 0, 0));
        try
        {
            var (x, y) = await _arduino.HomeAzAsync(ct);
            StatusChanged?.Invoke($"Screws homed. X→{x}  Y→{y}");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Homing failed: {ex.Message}");
        }
        finally { PhaseChanged?.Invoke(MotorPhaseInfo.Idle); }
    }
}
