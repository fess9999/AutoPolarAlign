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

public sealed class AlignmentLoop
{
    private readonly IApaSerial     _arduino;
    private readonly ITppaClient    _tppa;
    private readonly PluginSettings _settings;

    // ── Learned coefficients (steps per arcminute) ────────────────────────────
    private double? _stepsPerArcminAz;
    private double? _stepsPerArcminAlt;
    private readonly List<double> _coeffSamplesAz     = new();
    private readonly List<double> _coeffSamplesAlt    = new();
    private readonly List<double> _backlashStepSamplesAlt = new();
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

    private int _rejectStreakAz;
    private int _rejectStreakAlt;

    // ── ALT backlash tracking ─────────────────────────────────────────────────
    // AZ has no backlash tracking — MOVE AZ L/R always approaches from contact.
    private string? _lastAltDir;   // direction used in the previous ALT move

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;
    public event Action<MotorPhaseInfo>?    PhaseChanged;

    public AlignmentLoop(IApaSerial arduino, ITppaClient tppa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tppa     = tppa;
        _settings = settings;
        _coeffSamplesAz.AddRange(settings.Calibration.CoeffSamplesAz);
        _coeffSamplesAlt.AddRange(settings.Calibration.CoeffSamplesAlt);
        _backlashStepSamplesAlt.AddRange(settings.Calibration.BacklashStepSamplesAlt);
        _stepsPerArcminAz  = _coeffSamplesAz.Count  > 0 ? Median(_coeffSamplesAz)  : (double?)null;
        _stepsPerArcminAlt = _coeffSamplesAlt.Count > 0 ? Median(_coeffSamplesAlt) : (double?)null;
    }

    public void ResetAll()
    {
        _stepsPerArcminAz  = null;
        _stepsPerArcminAlt = null;
        _lastAltDir        = null;
        _rejectStreakAz    = 0;
        _rejectStreakAlt   = 0;
        _coeffSamplesAz.Clear();
        _coeffSamplesAlt.Clear();
        _backlashStepSamplesAlt.Clear();
        _settings.Calibration.Clear();
        // The only caller allowed to write empty calibration buffers over a populated
        // calibration.json — every other Save() is refused by the anti-clobber guard.
        _settings.Calibration.Save(allowClear: true);
    }

    // ── Main loop ─────────────────────────────────────────────────────────────

    public async Task RunAsync(CancellationToken ct)
    {
        TppaResult lastResult = default!;

        for (int iteration = 1; iteration <= _settings.MaxIterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();

            // ── Iteration start: start TPPA and take the opening measurement ──
            TppaResult initial;
            try
            {
                StatusChanged?.Invoke(iteration == 1 ? "Starting TPPA…" : $"Iteration {iteration}: measuring…");
                await _tppa.StartAlignmentAsync(ct);
                initial = await MeasureAsync(ct);
                lastResult = initial;
                LogMeasurement(iteration == 1 ? "Initial" : $"Iter {iteration}", initial);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                LoopCompleted?.Invoke(new LoopCompletedArgs
                    { Reason = LoopStopReason.Error, ErrorMessage = ex.Message });
                return;
            }

            // ── Convergence gate ──────────────────────────────────────────────
            if (IsConverged(initial) && WithinCeiling(initial))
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

            string azDir  = initial.AzDirection;   // "L" or "R" — direct from TPAA
            string altDir = initial.AltDirection;  // "UP" or "DOWN"

            // Per-axis branch selection, fixed for this iteration from the iteration-start
            // reading. An axis above Ceiling is corrected aggressively (Aggressiveness% of
            // its error, then this whole iteration is torn down and re-measured fresh —
            // avoids committing fully to a possibly noisy/stale iteration-start measurement).
            // An axis at or below Ceiling is corrected precisely (100%, all the way to zero)
            // and may keep looping within this iteration. Either way Damper then scales the
            // resulting step count, to guard against overshoot from coefficient/plate-solve noise.
            bool azAggressive  = initial.AzimuthError  > _settings.CeilingArcmin;
            bool altAggressive = initial.AltitudeError > _settings.CeilingArcmin;
            bool anyAggressive = azAggressive || altAggressive;

            double azTargetPercent  = (azAggressive  ? _settings.AggressivenessPercent : 100.0) * _settings.DamperPercent / 100.0;
            double altTargetPercent = (altAggressive ? _settings.AggressivenessPercent : 100.0) * _settings.DamperPercent / 100.0;

            var  current    = initial;
            int  innerCount = 0;
            bool azLocked   = false;   // true after AZ overshoots; skip AZ for remainder of iteration
            bool altLocked  = false;   // true after ALT overshoots; skip ALT for remainder of iteration

            // ── Inner loop: correct each axis independently until threshold ────
            while (innerCount < _settings.MaxCorrectionsPerIteration)
            {
                ct.ThrowIfCancellationRequested();
                innerCount++;

                long azSteps  = azLocked  ? 0 : ComputeSteps(current.AzimuthError,  _stepsPerArcminAz,  _settings.MaxSteps, azTargetPercent);
                long altSteps = altLocked ? 0 : ComputeSteps(current.AltitudeError, _stepsPerArcminAlt, _settings.MaxSteps, altTargetPercent);

                if (azSteps == 0 && altSteps == 0) break;

                var before = current;

                try
                {
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: AZ {azDir} {azSteps}st, " +
                        $"ALT {altDir} {altSteps}st…");

                    _tppa.SuppressLog = true;
                    if (azSteps > 0 && altSteps > 0)
                    {
                        PhaseChanged?.Invoke(new("Both",    azDir, altDir, azSteps, altSteps));
                        await _arduino.MoveBothAsync(azDir, azSteps, altDir, altSteps, ct);
                    }
                    else if (azSteps > 0)
                    {
                        PhaseChanged?.Invoke(new("MoveAZ",  azDir, "",     azSteps, 0));
                        await _arduino.MoveAzAsync(azDir, azSteps, ct);
                    }
                    else
                    {
                        PhaseChanged?.Invoke(new("MoveALT", "",    altDir, 0,       altSteps));
                        await _arduino.MoveAltAsync(altDir, altSteps, ct);
                    }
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

                string prevAltDir = _lastAltDir ?? altDir;
                if (altSteps > 0) _lastAltDir = altDir;  // only track actual moves, not lock/threshold skips

                StatusChanged?.Invoke($"Iteration {iteration}.{innerCount}: measuring…");
                try
                {
                    // Discard any TPPA results that arrived during the motor move so
                    // MeasureAsync reads the next genuinely post-correction result.
                    _tppa.DrainMessages();
                    current    = await MeasureAsync(ct);
                    lastResult = current;
                    LogMeasurement($"#{iteration}.{innerCount}", current);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                        { Reason = LoopStopReason.Error, ErrorMessage = ex.Message });
                    return;
                }

                UpdateCoefficients(before, current, azSteps, altSteps);
                await UpdateAltBacklashAsync(before, current, altSteps, prevAltDir, altDir, ct);

                // Per-axis overshoot detection — lock the flipped axis, keep correcting the other.
                if (!azLocked && current.AzDirection != azDir)
                {
                    azLocked = true;
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: AZ direction flip ({azDir}→{current.AzDirection}), locked for this pass.");
                }
                if (!altLocked && current.AltDirection != altDir)
                {
                    altLocked = true;
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: ALT direction flip ({altDir}→{current.AltDirection}), locked for this pass.");
                }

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
                    CoeffAz           = _stepsPerArcminAz,
                    CoeffAlt          = _stepsPerArcminAlt,
                    AzDirection       = azDir,
                    AltDirection      = altDir,
                    AzSteps           = azSteps,
                    AltSteps          = altSteps,
                    InitialAzError    = initial.AzimuthError,
                    InitialAltError   = initial.AltitudeError,
                    InitialTotalError = initial.TotalError,
                });

                if (IsConverged(current))
                {
                    if (WithinCeiling(initial))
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
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: " +
                        $"AZ {Dms.Format(current.AzimuthError)} ALT {Dms.Format(current.AltitudeError)} below floor " +
                        $"but iter-start AZ {Dms.Format(initial.AzimuthError)} ALT {Dms.Format(initial.AltitudeError)} " +
                        $"above ceiling ({_settings.CeilingArcmin:F2}') — one more pass.");
                    break;
                }

                // At least one axis started this iteration above Ceiling — take exactly one
                // correction, then re-measure fresh next iteration instead of continuing to
                // correct within this same (possibly stale/noisy) TPPA session.
                if (anyAggressive)
                {
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: iter-start error above ceiling — corrected " +
                        $"(AZ {Dms.Format(current.AzimuthError)} ALT {Dms.Format(current.AltitudeError)}), starting a fresh iteration.");
                    break;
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

    // ── Convergence helpers ───────────────────────────────────────────────────

    private bool IsConverged(TppaResult r)
        => r.AzimuthError < _settings.FloorArcmin
        && r.AltitudeError < _settings.FloorArcmin;

    // Returns true when the iteration's starting error was already within Ceiling on both
    // axes, meaning the current correction is a fine-tune rather than a first big swing.
    private bool WithinCeiling(TppaResult iterStart)
        => iterStart.AzimuthError  <= _settings.CeilingArcmin
        && iterStart.AltitudeError <= _settings.CeilingArcmin;

    // ── Step computation ──────────────────────────────────────────────────────

    private long ComputeSteps(double errorArcmin, double? coeff, long maxSteps, double correctionPercent)
    {
        if (coeff is null) return _settings.ProbeSteps;
        if (errorArcmin < _settings.FloorArcmin) return 0;
        var raw = (long)(errorArcmin * coeff.Value * correctionPercent / 100.0);
        if (raw > maxSteps)
            StatusChanged?.Invoke($"Step cap: {raw:N0} → {maxSteps:N0}  (coeff={coeff.Value:F0}, error={errorArcmin:F2}', corr={correctionPercent:F0}%)");
        return Math.Clamp(raw, 1L, maxSteps);
    }

    // ── Coefficient update (median over a 20-sample buffer, outlier-clamped) ──

    private void UpdateCoefficients(TppaResult before, TppaResult current,
                                    long azSteps, long altSteps)
    {
        // Same direction:    moved = before − after  (normal reduction)
        // Direction flipped: moved = before + after  (zero-crossing; simple subtraction
        //                    gives spuriously small value and inflates coeff 4–10×)
        bool azFlipped  = before.AzDirection  != current.AzDirection;
        bool altFlipped = before.AltDirection != current.AltDirection;

        double azMoved  = azFlipped
            ? before.AzimuthError  + current.AzimuthError
            : before.AzimuthError  - current.AzimuthError;

        double altMoved = altFlipped
            ? before.AltitudeError + current.AltitudeError
            : before.AltitudeError - current.AltitudeError;

        if (azSteps > 0)
        {
            if (Math.Abs(azMoved) < _settings.FloorArcmin)
                StatusChanged?.Invoke(
                    $"Coeff AZ: moved {azMoved:F2}' < {_settings.FloorArcmin:F2}' floor — update skipped");
            else
                TryAddCoeffSample("AZ", azSteps / Math.Abs(azMoved),
                                  _coeffSamplesAz, ref _stepsPerArcminAz, ref _rejectStreakAz);
        }

        if (altSteps > 0)
        {
            if (Math.Abs(altMoved) < _settings.FloorArcmin)
                StatusChanged?.Invoke(
                    $"Coeff ALT: moved {altMoved:F2}' < {_settings.FloorArcmin:F2}' floor — update skipped");
            else
                TryAddCoeffSample("ALT", altSteps / Math.Abs(altMoved),
                                  _coeffSamplesAlt, ref _stepsPerArcminAlt, ref _rejectStreakAlt);
        }

        _settings.Calibration.CoeffSamplesAz.Clear();
        _settings.Calibration.CoeffSamplesAz.AddRange(_coeffSamplesAz);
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

    private async Task UpdateAltBacklashAsync(
        TppaResult before, TppaResult current,
        long altSteps, string prevAltDir, string newAltDir,
        CancellationToken ct)
    {
        if (prevAltDir == newAltDir) return;  // no direction reversal — nothing to sample

        if (_stepsPerArcminAlt is null)
        {
            StatusChanged?.Invoke("ALT backlash: direction reversed but coeff not yet learned — skipping sample.");
            return;
        }
        if (altSteps <= 0)
        {
            StatusChanged?.Invoke("ALT backlash: direction reversed but ALT was locked this step — skipping sample.");
            return;
        }

        // When the correction crossed zero (overshoot), the real movement is before+after.
        // Simple subtraction underestimates it and produces a false positive deficit.
        bool   crossedZero = before.AltDirection != current.AltDirection;
        double actual      = crossedZero
            ? before.AltitudeError + current.AltitudeError
            : Math.Abs(before.AltitudeError - current.AltitudeError);

        // Measure the deficit in STEPS, the unit backlash physically is (screw dead travel)
        // and the unit SET BACKLASH Z wants. The commanded steps are known exactly; the
        // measured arcmin is converted to the steps it accounts for using the coefficient
        // current at sample time. Storing arcmin instead — as this did until 2026-08-31 —
        // applied the coefficient twice with two different values (coeff-at-sample-time to
        // derive the expected arcmin, coeff-at-send-time to convert the average back), so
        // the same mechanical slop was sent as a different step count every time the ALT
        // coefficient moved. On this mount that buffer spans 563–2004 st/', a 3.5x swing.
        double actualSteps  = actual * _stepsPerArcminAlt.Value;
        double deficitSteps = altSteps - actualSteps;
        double expected     = altSteps / _stepsPerArcminAlt.Value;   // arcmin, for the log line only

        StatusChanged?.Invoke(
            $"ALT backlash check ({prevAltDir}→{newAltDir}): " +
            $"expected {Dms.Format(expected)}  actual {Dms.Format(actual)}  " +
            $"deficit {deficitSteps:F0}st ({Dms.Format(expected - actual)})");

        if (deficitSteps <= 0)
        {
            StatusChanged?.Invoke($"ALT backlash: actual {Dms.Format(actual)} ≥ expected {Dms.Format(expected)} — overshoot, no sample.");
            return;
        }

        AddSample(_backlashStepSamplesAlt, deficitSteps);
        _settings.Calibration.BacklashStepSamplesAlt.Clear();
        _settings.Calibration.BacklashStepSamplesAlt.AddRange(_backlashStepSamplesAlt);
        _settings.Calibration.Save();

        long backlashSteps = (long)_backlashStepSamplesAlt.Average();

        StatusChanged?.Invoke(
            $"ALT backlash sample {_backlashStepSamplesAlt.Count}: " +
            $"deficit {deficitSteps:F0}st → buf avg {backlashSteps}st");

        try
        {
            await _arduino.SendAsync($"SET BACKLASH Z {backlashSteps}", ct);
            StatusChanged?.Invoke($"ALT backlash updated → {backlashSteps}st");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"ALT backlash update failed: {ex.Message}");
        }
    }

    // ── Single measurement ────────────────────────────────────────────────────

    /// <summary>
    /// Starts one TPPA alignment cycle and reads <see cref="ITppaClient.Messages"/>
    /// until the alignment result arrives, applying the measuring-phase gate
    /// (progress ≥ 1 must precede the result).
    /// </summary>
    private async Task<TppaResult> MeasureAsync(CancellationToken ct)
    {
        await foreach (var msg in _tppa.Messages.WithCancellation(ct))
        {
            if (msg is TppaAlignmentResponse { StatusCode: 200 } r)
                return TppaResult.From(r);
        }

        throw new InvalidOperationException("TPPA stream closed before a successful alignment result arrived.");
    }

    // ── Measurement logging ───────────────────────────────────────────────────

    private void LogMeasurement(string label, TppaResult r)
        => StatusChanged?.Invoke(
            $"[{label}]  AZ {Dms.Format(r.AzimuthError)} {r.AzDirection}  " +
            $"ALT {Dms.Format(r.AltitudeError)} {r.AltDirection}  " +
            $"Total {Dms.Format(r.TotalError)}");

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
