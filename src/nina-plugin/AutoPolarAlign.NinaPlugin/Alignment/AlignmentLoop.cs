using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tpaa;

namespace AutoPolarAlign.NinaPlugin.Alignment;

public sealed class IterationResult
{
    public int    Iteration          { get; init; }
    public double ErrorBefore        { get; init; }
    public double ErrorAfter         { get; init; }
    public double ImprovementFactor  { get; init; }
    public double? CoeffAz           { get; init; }
    public double? CoeffAlt          { get; init; }
    public string AzDirection        { get; init; } = "";
    public string AltDirection       { get; init; } = "";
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
    private readonly ITpaaClient    _tpaa;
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

    public AlignmentLoop(IApaSerial arduino, ITpaaClient tpaa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tpaa     = tpaa;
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
        TpaaResult initial;
        try
        {
            StatusChanged?.Invoke("Taking initial measurement…");
            initial = await _tpaa.RunOneAlignmentAsync(ct);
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
                initial = await _tpaa.RunOneAlignmentAsync(ct);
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
                current = await _tpaa.RunOneAlignmentAsync(ct);

                // Update learned coefficients (EMA — works even on overshoot)
                UpdateCoefficients(before, current, azSteps, altSteps);

                // Detect and accumulate ALT backlash on direction reversals
                await UpdateAltBacklashAsync(before, current, altSteps, prevAltDir, altDir, ct);

                IterationCompleted?.Invoke(new IterationResult
                {
                    Iteration         = iteration,
                    ErrorBefore       = before.TotalError,
                    ErrorAfter        = current.TotalError,
                    ImprovementFactor = before.TotalError > 0
                                        ? before.TotalError / Math.Max(current.TotalError, 0.001)
                                        : 1.0,
                    CoeffAz           = _stepsPerArcminAz,
                    CoeffAlt          = _stepsPerArcminAlt,
                    AzDirection       = azDir,
                    AltDirection      = altDir,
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
    }

    // ── Convergence helpers ───────────────────────────────────────────────────

    private bool IsConverged(TpaaResult r)
        => r.AzimuthError < _settings.ThresholdArcmin
        && r.AltitudeError < _settings.ThresholdArcmin;

    /// <summary>
    /// Returns true when the iteration's starting error was small enough
    /// that convergence is trustworthy (not a fluke from a large initial error).
    /// </summary>
    private bool ConvergenceQualifies(TpaaResult iterStart)
    {
        double gate = _settings.ConvergenceN * _settings.ThresholdArcmin;
        return iterStart.AzimuthError  <= gate
            && iterStart.AltitudeError <= gate;
    }

    // ── Step computation ──────────────────────────────────────────────────────

    private long ComputeSteps(double errorArcmin, double? coeff)
    {
        if (coeff is null) return _settings.ProbeSteps;
        return Math.Max(1L, (long)(errorArcmin * coeff.Value * _settings.CorrectionFactor));
    }

    // ── Coefficient update (exponential moving average) ───────────────────────

    private void UpdateCoefficients(TpaaResult before, TpaaResult current,
                                    long azSteps, long altSteps)
    {
        // Reduction = how many arcmin the error dropped (positive = improvement).
        // Valid even on overshoot: the sign of reduction tells us over/under-shot,
        // but the magnitude gives a valid coefficient sample.
        double azRed  = before.AzimuthError  - current.AzimuthError;
        double altRed = before.AltitudeError - current.AltitudeError;

        if (azSteps > 0 && Math.Abs(azRed) > _settings.NoiseFloorArcmin)
        {
            double c = azSteps / Math.Abs(azRed);
            _stepsPerArcminAz = _stepsPerArcminAz is null
                ? c
                : _stepsPerArcminAz.Value * 0.6 + c * 0.4;
        }

        if (altSteps > 0 && Math.Abs(altRed) > _settings.NoiseFloorArcmin)
        {
            double c = altSteps / Math.Abs(altRed);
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
        TpaaResult before, TpaaResult current,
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
        TpaaResult initial, string azDir, string altDir, CancellationToken ct)
    {
        int   probeSteps = _settings.ProbeSteps;
        int   retries    = 0;

        while (retries <= _settings.MaxProbeRetries)
        {
            ct.ThrowIfCancellationRequested();

            var before = await _tpaa.RunOneAlignmentAsync(ct);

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

            var after = await _tpaa.RunOneAlignmentAsync(ct);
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

    // ── Post-PA homing ────────────────────────────────────────────────────────

    /// <summary>
    /// After convergence: SEEK both AZ screws to contact so the rod is clamped
    /// from both sides and the mount is mechanically stable.
    /// </summary>
    public async Task HomeScrewsAsync(CancellationToken ct)
    {
        StatusChanged?.Invoke("Homing screws to contact…");
        try
        {
            long cx = await _arduino.SeekAsync("X", _settings.SeekRangeSteps, ct);
            long cy = await _arduino.SeekAsync("Y", _settings.SeekRangeSteps, ct);
            StatusChanged?.Invoke($"Screws homed. X→{cx}  Y→{cy}");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Homing failed: {ex.Message}");
        }
    }
}
