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

public sealed class AlignmentLoop
{
    private readonly IApaSerial     _arduino;
    private readonly ITppaClient    _tppa;
    private readonly PluginSettings _settings;

    // ── Learned coefficients (steps per arcminute) ────────────────────────────
    // Updated via exponential moving average after each correction.
    private double? _stepsPerArcminAz;
    private double? _stepsPerArcminAlt;

    // ── ALT backlash tracking ─────────────────────────────────────────────────
    // AZ has no backlash tracking — MOVE AZ L/R always approaches from contact.
    private string? _lastAltDir;               // direction used in the previous ALT move
    private double  _altBacklashAccumulator;   // sum of detected backlash (arcmin → steps)
    private int     _altBacklashSamples;

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;

    public AlignmentLoop(IApaSerial arduino, ITppaClient tppa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tppa     = tppa;
        _settings = settings;
    }

    public void ResetCoefficients()
    {
        _stepsPerArcminAz  = null;
        _stepsPerArcminAlt = null;
        _lastAltDir        = null;
        _altBacklashAccumulator = 0;
        _altBacklashSamples     = 0;
    }

    // ── Main loop ─────────────────────────────────────────────────────────────

    public async Task RunAsync(CancellationToken ct)
    {
        TppaResult initial;
        try
        {
            StatusChanged?.Invoke("Taking initial measurement…");
            initial = await _tppa.RunOneAlignmentAsync(ct);
            LogMeasurement("Initial", initial);
        }
        catch (Exception ex)
        {
            LoopCompleted?.Invoke(new LoopCompletedArgs
                { Reason = LoopStopReason.Error, ErrorMessage = ex.Message });
            return;
        }

        for (int iteration = 1; iteration <= _settings.MaxIterations; iteration++)
        {
            ct.ThrowIfCancellationRequested();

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

            // ── Cold-start probe (coefficient(s) unknown) ─────────────────────
            if (_stepsPerArcminAz is null || _stepsPerArcminAlt is null)
            {
                StatusChanged?.Invoke($"Iteration {iteration}: cold-start probe…");
                bool ok = await TryProbeAsync(initial, azDir, altDir, ct);
                if (!ok)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                    {
                        Reason       = LoopStopReason.Error,
                        ErrorMessage = "No measurable mount movement after probing. " +
                                       "Check serial connection, motor power, and AZ_MAP / ALT_UP_SIGN config."
                    });
                    return;
                }
                // Re-measure after probe so current state is fresh
                initial = await _tppa.RunOneAlignmentAsync(ct);
                LogMeasurement("Post-probe", initial);
                azDir   = initial.AzDirection;
                altDir  = initial.AltDirection;
            }

            var current    = initial;
            int innerCount = 0;

            // ── Inner loop: same direction per axis until threshold or flip ───
            while (innerCount < _settings.MaxCorrectionsPerIteration)
            {
                ct.ThrowIfCancellationRequested();
                innerCount++;

                long azSteps  = ComputeSteps(current.AzimuthError,  _stepsPerArcminAz);
                long altSteps = ComputeSteps(current.AltitudeError, _stepsPerArcminAlt);

                var before = current;

                try
                {
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: AZ {azDir} {azSteps}st, " +
                        $"ALT {altDir} {altSteps}st…");

                    // Simultaneous when both axes need movement (compound firmware command);
                    // fall back to per-axis calls when only one axis needs correction.
                    if (azSteps > 0 && altSteps > 0)
                        await _arduino.MoveBothAsync(azDir, azSteps, altDir, altSteps, ct);
                    else if (azSteps > 0)
                        await _arduino.MoveAzAsync(azDir, azSteps, ct);
                    else if (altSteps > 0)
                        await _arduino.MoveAltAsync(altDir, altSteps, ct);
                }
                catch (Exception ex)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                        { Reason = LoopStopReason.Error, ErrorMessage = $"Motor error: {ex.Message}" });
                    return;
                }

                string prevAltDir = _lastAltDir ?? altDir;
                _lastAltDir = altDir;

                StatusChanged?.Invoke($"Iteration {iteration}.{innerCount}: measuring…");
                current = await _tppa.RunOneAlignmentAsync(ct);
                LogMeasurement($"#{iteration}.{innerCount}", current);

                // Update learned coefficients (EMA — works even on overshoot)
                UpdateCoefficients(before, current, azSteps, altSteps);

                // Detect and accumulate ALT backlash on direction reversals
                await UpdateAltBacklashAsync(before, current, altSteps, prevAltDir, altDir, ct);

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

                // Direction flip = overshoot → end inner loop, start fresh iteration
                bool azFlipped  = current.AzDirection  != azDir;
                bool altFlipped = current.AltDirection != altDir;
                if (azFlipped || altFlipped)
                {
                    StatusChanged?.Invoke(
                        $"Iteration {iteration}.{innerCount}: direction flip " +
                        $"(AZ: {azDir}→{current.AzDirection}, ALT: {altDir}→{current.AltDirection}) — " +
                        "starting new iteration.");
                    break;
                }

                // Threshold reached — check convergence quality gate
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
                    else
                    {
                        StatusChanged?.Invoke(
                            $"Iteration {iteration}.{innerCount}: below threshold " +
                            $"({current.TotalError:F2}') but initial error " +
                            $"({initial.TotalError:F2}') > {_settings.ConvergenceN:F1}× threshold — continuing.");
                        break;
                    }
                }
            }

            if (innerCount >= _settings.MaxCorrectionsPerIteration)
            {
                StatusChanged?.Invoke(
                    $"Iteration {iteration}: reached MaxCorrectionsPerIteration ({_settings.MaxCorrectionsPerIteration}) — next iteration.");
            }

            initial = current; // carry forward for next outer iteration
        }

        LoopCompleted?.Invoke(new LoopCompletedArgs
        {
            Reason     = LoopStopReason.MaxIterations,
            FinalError = initial.TotalError,
            Iterations = _settings.MaxIterations
        });
        await HomeScrewsAsync(ct);
    }

    // ── Convergence helpers ───────────────────────────────────────────────────

    private bool IsConverged(TppaResult r)
        => r.AzimuthError < _settings.ThresholdArcmin
        && r.AltitudeError < _settings.ThresholdArcmin;

    /// <summary>
    /// Returns true when the iteration's starting error was small enough
    /// that convergence is trustworthy (not a fluke from a large initial error).
    /// </summary>
    private bool ConvergenceQualifies(TppaResult iterStart)
    {
        double gate = _settings.ConvergenceN * _settings.ThresholdArcmin;
        return iterStart.AzimuthError  <= gate
            && iterStart.AltitudeError <= gate;
    }

    // ── Step computation ──────────────────────────────────────────────────────

    private long ComputeSteps(double errorArcmin, double? coeff)
    {
        if (coeff is null) return _settings.ProbeSteps;
        // Don't issue moves below the noise floor — they don't move the mount
        // meaningfully and waste time. Return 0 so the caller skips the axis.
        if (errorArcmin < _settings.NoiseFloorArcmin) return 0;
        long steps = (long)(errorArcmin * coeff.Value * _settings.CorrectionFactor);
        return Math.Max(1L, steps);
    }

    // ── Coefficient update (exponential moving average) ───────────────────────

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
        double azMoved  = before.AzDirection == current.AzDirection
            ? before.AzimuthError  - current.AzimuthError
            : before.AzimuthError  + current.AzimuthError;

        double altMoved = before.AltDirection == current.AltDirection
            ? before.AltitudeError - current.AltitudeError
            : before.AltitudeError + current.AltitudeError;

        if (azSteps > 0 && Math.Abs(azMoved) > _settings.NoiseFloorArcmin)
        {
            double c = azSteps / Math.Abs(azMoved);
            _stepsPerArcminAz = _stepsPerArcminAz is null
                ? c
                : _stepsPerArcminAz.Value * 0.6 + c * 0.4;
        }

        if (altSteps > 0 && Math.Abs(altMoved) > _settings.NoiseFloorArcmin)
        {
            double c = altSteps / Math.Abs(altMoved);
            _stepsPerArcminAlt = _stepsPerArcminAlt is null
                ? c
                : _stepsPerArcminAlt.Value * 0.6 + c * 0.4;
        }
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
        // Only act on direction reversals with a known coefficient
        if (prevAltDir == newAltDir) return;
        if (_stepsPerArcminAlt is null) return;
        if (altSteps <= 0) return;

        double expected  = altSteps / _stepsPerArcminAlt.Value; // arcmin we expected to move
        double actual    = Math.Abs(before.AltitudeError - current.AltitudeError);
        double deficit   = expected - actual;                    // arcmin "lost" to backlash

        if (deficit < _settings.NoiseFloorArcmin) return;       // within noise — ignore

        long backlashSteps = (long)(deficit * _stepsPerArcminAlt.Value);
        _altBacklashAccumulator += backlashSteps;
        _altBacklashSamples++;

        StatusChanged?.Invoke(
            $"ALT backlash sample {_altBacklashSamples}: {backlashSteps}st " +
            $"(deficit {deficit:F3}')");

        // Apply once we have at least 2 samples for stability
        if (_altBacklashSamples >= 2)
        {
            long avg = (long)(_altBacklashAccumulator / _altBacklashSamples);
            try
            {
                await _arduino.SendAsync($"SET BACKLASH Z {avg}", ct);
                StatusChanged?.Invoke($"ALT backlash updated: {avg} steps");
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"ALT backlash update failed: {ex.Message}");
            }
        }
    }

    // ── Cold-start probe ──────────────────────────────────────────────────────

    private async Task<bool> TryProbeAsync(
        TppaResult initial, string azDir, string altDir, CancellationToken ct)
    {
        int   probeSteps = _settings.ProbeSteps;
        int   retries    = 0;

        while (retries <= _settings.MaxProbeRetries)
        {
            ct.ThrowIfCancellationRequested();

            var before = await _tppa.RunOneAlignmentAsync(ct);
            LogMeasurement("Probe-pre", before);

            try
            {
                StatusChanged?.Invoke($"Probe: AZ {azDir} {probeSteps}st, ALT {altDir} {probeSteps}st (simultaneous)…");
                await _arduino.MoveBothAsync(azDir, probeSteps, altDir, probeSteps, ct);
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"Probe motor error: {ex.Message}");
                return false;
            }

            var after = await _tppa.RunOneAlignmentAsync(ct);
            LogMeasurement("Probe-post", after);

            // Use zero-crossing formula for display too — magnitude difference is misleading
            // when the error crossed zero during the probe.
            double azMoved  = before.AzDirection == after.AzDirection
                ? before.AzimuthError  - after.AzimuthError
                : before.AzimuthError  + after.AzimuthError;
            double altMoved = before.AltDirection == after.AltDirection
                ? before.AltitudeError - after.AltitudeError
                : before.AltitudeError + after.AltitudeError;
            string crossNote =
                (before.AzDirection  != after.AzDirection  ? " [AZ crossed zero]"  : "") +
                (before.AltDirection != after.AltDirection ? " [ALT crossed zero]" : "");
            StatusChanged?.Invoke(
                $"Probe Δ: AZ {azMoved:+0.000;-0.000}'  ALT {altMoved:+0.000;-0.000}'" +
                $"{crossNote}  (noise floor {_settings.NoiseFloorArcmin:F3}')");

            UpdateCoefficients(before, after, probeSteps, probeSteps);

            bool azOk  = _stepsPerArcminAz  is not null;
            bool altOk = _stepsPerArcminAlt is not null;

            if (azOk && altOk)
            {
                StatusChanged?.Invoke(
                    $"Probe succeeded: AZ {_stepsPerArcminAz:F1} st/arcmin, " +
                    $"ALT {_stepsPerArcminAlt:F1} st/arcmin");
                return true;
            }

            if (retries < _settings.MaxProbeRetries)
            {
                probeSteps *= 2;
                retries++;
                StatusChanged?.Invoke(
                    $"Probe too small (no measurable movement) — retrying with {probeSteps} steps.");
            }
            else
            {
                break;
            }
        }

        return false;
    }

    // ── Measurement logging ───────────────────────────────────────────────────

    private void LogMeasurement(string label, TppaResult r)
        => StatusChanged?.Invoke(
            $"[{label}]  AZ {r.AzimuthError:F3}' {r.AzDirection}  " +
            $"ALT {r.AltitudeError:F3}' {r.AltDirection}  " +
            $"Total {r.TotalError:F3}'");

    // ── Post-PA homing ────────────────────────────────────────────────────────

    /// <summary>
    /// After convergence: drive both AZ screws to rod contact simultaneously
    /// (HOME AZ command) so the rod is clamped from both sides and the mount
    /// is mechanically stable. Travel limit = firmware's max_approach_steps.
    /// </summary>
    public async Task HomeScrewsAsync(CancellationToken ct)
    {
        StatusChanged?.Invoke("Homing screws to contact…");
        try
        {
            var (x, y) = await _arduino.HomeAzAsync(ct);
            StatusChanged?.Invoke($"Screws homed. X→{x}  Y→{y}");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Homing failed: {ex.Message}");
        }
    }
}
