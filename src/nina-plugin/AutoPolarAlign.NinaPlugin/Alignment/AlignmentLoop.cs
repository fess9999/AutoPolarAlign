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
    private readonly ApaSerial   _arduino;
    private readonly ITpaaClient _tpaa;
    private readonly PluginSettings _settings;

    private double? _stepsPerArcminAz;
    private double? _stepsPerArcminAlt;

    public int AzMapX { get; set; } = 1;

    // ── Contact position memory ──────────────────────────────────────────────
    // AccelStepper positions where each motor's screw tip touches the rod.
    // Updated by dead-reckoning after every correction:
    //   When X pushes N:  lastContactX += N,  lastContactY -= N
    //   When Y pushes N:  lastContactY += N,  lastContactX -= N
    // Initialized from real positions after first TPAA-confirmed correction.
    private long? _lastContactX;
    private long? _lastContactY;

    // Expose so VM can display last known contact (updated after each SEEK)
    public long? LastContactX => _lastContactX;
    public long? LastContactY => _lastContactY;

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;

    public AlignmentLoop(ApaSerial arduino, ITpaaClient tpaa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tpaa     = tpaa;
        _settings = settings;
    }

    public void ResetCoefficients()
    {
        _stepsPerArcminAz  = null;
        _stepsPerArcminAlt = null;
    }

    // ── Main loop ────────────────────────────────────────────────────────────

    public async Task RunAsync(CancellationToken ct)
    {
        int  probeSteps   = _settings.ProbeSteps;
        int  probeRetries = 0;
        const int MaxProbeRetries = 3;

        TpaaResult current;
        try
        {
            StatusChanged?.Invoke("Taking initial measurement…");
            current = await _tpaa.RunOneAlignmentAsync(ct);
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

            // ── Convergence check ────────────────────────────────────────────
            if (current.TotalError < _settings.ToleranceArcsec / 60.0)
            {
                StatusChanged?.Invoke($"Error {current.TotalError:F2}' below tolerance — confirming…");
                var confirm = await _tpaa.RunOneAlignmentAsync(ct);
                if (confirm.TotalError < _settings.ToleranceArcsec / 60.0)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                    {
                        Reason     = LoopStopReason.Converged,
                        FinalError = confirm.TotalError,
                        Iterations = iteration
                    });
                    await HomeScrewsAsync(ct);
                    return;
                }
                current = confirm;
            }

            // ── Compute correction ───────────────────────────────────────────
            long azSteps, altSteps;

            if (_stepsPerArcminAz is null)
            {
                azSteps = probeSteps;
                StatusChanged?.Invoke($"Iteration {iteration}: probing AZ ({probeSteps} steps)…");
            }
            else
            {
                azSteps = (long)(current.AzimuthError * _stepsPerArcminAz.Value * _settings.CorrectionFactor);
                StatusChanged?.Invoke($"Iteration {iteration}: AZ correction {azSteps} steps…");
            }

            altSteps = _stepsPerArcminAlt is null
                ? probeSteps
                : (long)(current.AltitudeError * _stepsPerArcminAlt.Value * _settings.CorrectionFactor);

            var before = current;

            // ── Apply correction (retract → seek contact → push) ─────────────
            try
            {
                bool xPushes    = (azSteps > 0 && AzMapX > 0) || (azSteps < 0 && AzMapX < 0);
                string pushAxis    = xPushes ? "X" : "Y";
                string retractAxis = xPushes ? "Y" : "X";

                // 1. Retract idle motor so it cannot block the rod
                await _arduino.MoveAsync($"JOG {retractAxis} -{_settings.SafetyRetractSteps}", ct);

                // 2. Seek pushing motor until it touches the rod
                long contactPos = await _arduino.SeekAsync(pushAxis, _settings.SeekRangeSteps, ct);
                if (xPushes) _lastContactX = contactPos;
                else         _lastContactY = contactPos;

                // 3. Push correction steps from confirmed contact
                long pushSteps = Math.Abs(azSteps);
                if (pushSteps > 0)
                    await _arduino.MoveAsync($"JOG {pushAxis} {pushSteps}", ct);

                // 4. ALT correction (independent axis)
                if (altSteps != 0)
                    await _arduino.MoveAsync($"MOVE ALT {altSteps}", ct);
            }
            catch (Exception ex)
            {
                LoopCompleted?.Invoke(new LoopCompletedArgs
                    { Reason = LoopStopReason.Error, ErrorMessage = $"Arduino: {ex.Message}" });
                return;
            }

            // ── Measure result ───────────────────────────────────────────────
            StatusChanged?.Invoke($"Iteration {iteration}: measuring result…");
            current = await _tpaa.RunOneAlignmentAsync(ct);

            // ── Update coefficients ──────────────────────────────────────────
            double azReduced  = before.AzimuthError  - current.AzimuthError;
            double altReduced = before.AltitudeError - current.AltitudeError;

            bool azUpdated  = false;
            bool altUpdated = false;

            if (Math.Abs(azReduced)  > _settings.NoiseFloorArcmin && azSteps  != 0)
            { _stepsPerArcminAz  = azSteps  / azReduced; azUpdated  = true; }
            if (Math.Abs(altReduced) > _settings.NoiseFloorArcmin && altSteps != 0)
            { _stepsPerArcminAlt = altSteps / altReduced; altUpdated = true; }

            if (_stepsPerArcminAz is null && !azUpdated && _stepsPerArcminAlt is null && !altUpdated)
            {
                if (probeRetries < MaxProbeRetries)
                {
                    probeSteps *= 2;
                    probeRetries++;
                    StatusChanged?.Invoke($"Probe too small — retrying with {probeSteps} steps.");
                }
                else
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                    {
                        Reason       = LoopStopReason.Error,
                        ErrorMessage = "No measurable mount movement. Check serial, motor power, and AZ_MAP."
                    });
                    return;
                }
            }

            double improvement = before.TotalError > 0
                ? before.TotalError / Math.Max(current.TotalError, 0.01)
                : 1.0;

            IterationCompleted?.Invoke(new IterationResult
            {
                Iteration         = iteration,
                ErrorBefore       = before.TotalError,
                ErrorAfter        = current.TotalError,
                ImprovementFactor = improvement,
                CoeffAz           = _stepsPerArcminAz,
                CoeffAlt          = _stepsPerArcminAlt
            });
        }

        LoopCompleted?.Invoke(new LoopCompletedArgs
        {
            Reason     = LoopStopReason.MaxIterations,
            FinalError = current.TotalError,
            Iterations = _settings.MaxIterations
        });
    }

    // ── Contact position management ──────────────────────────────────────────


    // ── Post-PA homing ───────────────────────────────────────────────────────

    /// <summary>
    /// After convergence: move both screws to their contact positions so the rod
    /// is held from both sides, ready for the next session.
    /// The last-pushing motor is already at contact; only the retracted one moves.
    /// </summary>
    public async Task HomeScrewsAsync(CancellationToken ct)
    {
        StatusChanged?.Invoke("Homing screws to contact…");
        try
        {
            long cx = await _arduino.SeekAsync("X", _settings.SeekRangeSteps, ct);
            long cy = await _arduino.SeekAsync("Y", _settings.SeekRangeSteps, ct);
            _lastContactX = cx;
            _lastContactY = cy;
            StatusChanged?.Invoke($"Screws homed. X→{cx}  Y→{cy}");
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Homing failed: {ex.Message}");
        }
    }
}
