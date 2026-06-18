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
    // Each valid measurement adds a sample; the active coeff is the rolling median.
    // Median is robust to individual bad measurements that slip past the noise floor.
    private double? _stepsPerArcminAz;
    private double? _stepsPerArcminAlt;
    private readonly List<double> _coeffSamplesAz  = new();
    private readonly List<double> _coeffSamplesAlt = new();
    private const int MaxCoeffSamples = 20;

    // ── ALT backlash tracking ─────────────────────────────────────────────────
    // AZ has no backlash tracking — MOVE AZ L/R always approaches from contact.
    private string? _lastAltDir;               // direction used in the previous ALT move
    private double  _altBacklashAccumulator;   // sum of detected backlash (arcmin → steps)
    private int     _altBacklashSamples;

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;
    public event Action<MotorPhaseInfo>?    PhaseChanged;

    public AlignmentLoop(IApaSerial arduino, ITppaClient tppa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tppa     = tppa;
        _settings = settings;
        _stepsPerArcminAz  = settings.LearnedCoeffAz;
        _stepsPerArcminAlt = settings.LearnedCoeffAlt;
        // Seed the sample window from persisted values so the first correction
        // uses the learned coeff rather than falling back to ProbeSteps.
        if (settings.LearnedCoeffAz.HasValue)  _coeffSamplesAz.Add(settings.LearnedCoeffAz.Value);
        if (settings.LearnedCoeffAlt.HasValue) _coeffSamplesAlt.Add(settings.LearnedCoeffAlt.Value);
    }

    public void ResetCoefficients()
    {
        _stepsPerArcminAz  = null;
        _stepsPerArcminAlt = null;
        _lastAltDir        = null;
        _altBacklashAccumulator = 0;
        _altBacklashSamples     = 0;
        _coeffSamplesAz.Clear();
        _coeffSamplesAlt.Clear();
        _settings.LearnedCoeffAz  = null;
        _settings.LearnedCoeffAlt = null;
        _settings.Save();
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
            if (IsConverged(initial) && ConvergenceQualifies(initial))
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

            var  current    = initial;
            int  innerCount = 0;
            bool azLocked   = false;   // true after AZ overshoots; skip AZ for remainder of iteration
            bool altLocked  = false;   // true after ALT overshoots; skip ALT for remainder of iteration

            // ── Inner loop: correct each axis independently until threshold ────
            while (innerCount < _settings.MaxCorrectionsPerIteration)
            {
                ct.ThrowIfCancellationRequested();
                innerCount++;

                long azSteps  = azLocked  ? 0 : ComputeSteps(current.AzimuthError,  _stepsPerArcminAz,  _settings.MaxSteps);
                long altSteps = altLocked ? 0 : ComputeSteps(current.AltitudeError, _stepsPerArcminAlt, _settings.MaxSteps);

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
                });

                if (IsConverged(current))
                {
                    if (ConvergenceQualifies(initial))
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
                        $"AZ {Dms.Format(current.AzimuthError)} ALT {Dms.Format(current.AltitudeError)} below threshold " +
                        $"but iter-start AZ {Dms.Format(initial.AzimuthError)} ALT {Dms.Format(initial.AltitudeError)} " +
                        $"> {_settings.ConvergenceN:F1}× threshold — one more pass.");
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
        => r.AzimuthError < _settings.ThresholdArcmin
        && r.AltitudeError < _settings.ThresholdArcmin;

    // Returns true when the iteration's starting error was already within N×threshold,
    // meaning the current correction is a fine-tune rather than a first big swing.
    private bool ConvergenceQualifies(TppaResult iterStart)
    {
        double gate = _settings.ConvergenceN * _settings.ThresholdArcmin;
        return iterStart.AzimuthError  <= gate
            && iterStart.AltitudeError <= gate;
    }

    // ── Step computation ──────────────────────────────────────────────────────

    private long ComputeSteps(double errorArcmin, double? coeff, long maxSteps)
    {
        if (coeff is null) return _settings.ProbeSteps;
        if (errorArcmin < _settings.ThresholdArcmin) return 0;
        var raw = (long)(errorArcmin * coeff.Value * _settings.CorrectionPercent / 100.0);
        if (raw > maxSteps)
            StatusChanged?.Invoke($"Step cap: {raw:N0} → {maxSteps:N0}  (coeff={coeff.Value:F0}, error={errorArcmin:F2}', corr={_settings.CorrectionPercent}%)");
        return Math.Clamp(raw, 1L, maxSteps);
    }

    // ── Coefficient update (rolling median) ──────────────────────────────────

    private void UpdateCoefficients(TppaResult before, TppaResult current,
                                    long azSteps, long altSteps)
    {
        // When a correction overshoots zero the error direction flips.
        // In that case the actual arcmin moved = before + after (the motor passed through
        // zero and came out the other side).  Using before − after gives a spuriously small
        // number and inflates the learned coefficient by 4–10×, causing divergence.
        //
        //  Same direction:   moved = before − after   (normal reduction)
        //  Direction flipped: moved = before + after  (zero-crossing)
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
            if (Math.Abs(azMoved) < _settings.ThresholdArcmin)
                StatusChanged?.Invoke(
                    $"Coeff AZ: moved {azMoved:F2}' < {_settings.ThresholdArcmin:F2}' threshold — update skipped");
            else
            {
                double c = azSteps / Math.Abs(azMoved);
                AddCoeffSample(_coeffSamplesAz, c);
                _stepsPerArcminAz = CoeffMedian(_coeffSamplesAz);
                StatusChanged?.Invoke(
                    $"Coeff AZ: sample {c:F0} → median {_stepsPerArcminAz:F0} (n={_coeffSamplesAz.Count})");
            }
        }

        if (altSteps > 0)
        {
            if (Math.Abs(altMoved) < _settings.ThresholdArcmin)
                StatusChanged?.Invoke(
                    $"Coeff ALT: moved {altMoved:F2}' < {_settings.ThresholdArcmin:F2}' threshold — update skipped");
            else
            {
                double c = altSteps / Math.Abs(altMoved);
                AddCoeffSample(_coeffSamplesAlt, c);
                _stepsPerArcminAlt = CoeffMedian(_coeffSamplesAlt);
                StatusChanged?.Invoke(
                    $"Coeff ALT: sample {c:F0} → median {_stepsPerArcminAlt:F0} (n={_coeffSamplesAlt.Count})");
            }
        }

        _settings.LearnedCoeffAz  = _stepsPerArcminAz;
        _settings.LearnedCoeffAlt = _stepsPerArcminAlt;
        _settings.Save();
    }

    private static void AddCoeffSample(List<double> samples, double c)
    {
        samples.Add(c);
        if (samples.Count > MaxCoeffSamples)
            samples.RemoveAt(0);
    }

    private static double CoeffMedian(List<double> samples)
    {
        var sorted = samples.OrderBy(x => x).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 0
            ? (sorted[mid - 1] + sorted[mid]) / 2.0
            : sorted[mid];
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

        double expected  = altSteps / _stepsPerArcminAlt.Value;
        // When the correction crossed zero (overshoot), the real movement is before+after.
        // Simple subtraction underestimates it and produces a false positive deficit.
        bool   crossedZero = before.AltDirection != current.AltDirection;
        double actual      = crossedZero
            ? before.AltitudeError + current.AltitudeError
            : Math.Abs(before.AltitudeError - current.AltitudeError);
        double deficit   = expected - actual;

        StatusChanged?.Invoke(
            $"ALT backlash check ({prevAltDir}→{newAltDir}): " +
            $"expected {Dms.Format(expected)}  actual {Dms.Format(actual)}  deficit {Dms.Format(deficit)}");

        if (deficit <= 0)
        {
            StatusChanged?.Invoke($"ALT backlash: actual {Dms.Format(actual)} > expected {Dms.Format(expected)} — overshoot, no sample.");
            return;
        }

        long backlashSteps = (long)(deficit * _stepsPerArcminAlt.Value);
        _altBacklashAccumulator += backlashSteps;
        _altBacklashSamples++;

        StatusChanged?.Invoke(
            $"ALT backlash sample {_altBacklashSamples}: " +
            $"expected {Dms.Format(expected)}  actual {Dms.Format(actual)}  deficit {Dms.Format(deficit)} → {backlashSteps}st  " +
            $"(acc {_altBacklashAccumulator}st / {_altBacklashSamples} samples)");

        // Apply once we have at least 2 samples for stability
        if (_altBacklashSamples >= 2)
        {
            long avg = (long)(_altBacklashAccumulator / _altBacklashSamples);
            try
            {
                await _arduino.SendAsync($"SET BACKLASH Z {avg}", ct);
                StatusChanged?.Invoke($"ALT backlash updated → {avg}st");
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"ALT backlash update failed: {ex.Message}");
            }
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
