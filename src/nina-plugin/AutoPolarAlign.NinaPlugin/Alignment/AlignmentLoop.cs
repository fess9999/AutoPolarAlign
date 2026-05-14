using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tpaa;

namespace AutoPolarAlign.NinaPlugin.Alignment;

public sealed class IterationResult
{
    public int    Iteration          { get; init; }
    public double ErrorBefore        { get; init; }   // arcmin
    public double ErrorAfter         { get; init; }   // arcmin
    public double ImprovementFactor  { get; init; }   // errorBefore/errorAfter
    public double? CoeffAz           { get; init; }   // steps/arcmin (null = not yet derived)
    public double? CoeffAlt          { get; init; }
}

public enum LoopStopReason { Converged, MaxIterations, Cancelled, Error }

public sealed class LoopCompletedArgs
{
    public LoopStopReason Reason         { get; init; }
    public double         FinalError     { get; init; }
    public int            Iterations     { get; init; }
    public string?        ErrorMessage   { get; init; }
}

public sealed class AlignmentLoop
{
    private readonly ApaSerial       _arduino;
    private readonly TpaaWsClient    _tpaa;
    private readonly PluginSettings  _settings;

    // Learned step/arcmin coefficients — null until first successful measurement.
    // Sign is baked in: negative means positive steps increased the error.
    private double? _stepsPerArcminAz;
    private double? _stepsPerArcminAlt;

    // AZ_MAP values read from Arduino config on connect.
    public int AzMapX { get; set; } = 1;

    public event Action<IterationResult>?   IterationCompleted;
    public event Action<LoopCompletedArgs>? LoopCompleted;
    public event Action<string>?            StatusChanged;

    public AlignmentLoop(ApaSerial arduino, TpaaWsClient tpaa, PluginSettings settings)
    {
        _arduino  = arduino;
        _tpaa     = tpaa;
        _settings = settings;
    }

    /// <summary>Reset learned coefficients. Call at session start.</summary>
    public void ResetCoefficients()
    {
        _stepsPerArcminAz  = null;
        _stepsPerArcminAlt = null;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        int   probeSteps     = _settings.ProbeSteps;
        int   probeRetries   = 0;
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

            // ── Termination check ────────────────────────────────────────────
            if (current.TotalError < _settings.ToleranceArcsec / 60.0)   // TPAA reports arcmin; tolerance is in arcsec
            {
                StatusChanged?.Invoke($"Error {current.TotalError:F2}' below tolerance — confirming…");
                var confirm = await _tpaa.RunOneAlignmentAsync(ct);
                if (confirm.TotalError < _settings.ToleranceArcsec / 60.0)
                {
                    LoopCompleted?.Invoke(new LoopCompletedArgs
                    {
                        Reason       = LoopStopReason.Converged,
                        FinalError   = confirm.TotalError,
                        Iterations   = iteration
                    });
                    return;
                }
                // One measurement was noisy — use the fresh result and keep correcting.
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

            if (_stepsPerArcminAlt is null)
            {
                altSteps = probeSteps;
            }
            else
            {
                altSteps = (long)(current.AltitudeError * _stepsPerArcminAlt.Value * _settings.CorrectionFactor);
            }

            var before = current;

            // ── Apply correction ─────────────────────────────────────────────
            try
            {
                await _arduino.MoveWithSafetyAsync(
                    azSteps, altSteps,
                    AzMapX, _settings.SafetyRetractSteps,
                    ct);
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
            {
                _stepsPerArcminAz  = azSteps  / azReduced;
                azUpdated = true;
            }
            if (Math.Abs(altReduced) > _settings.NoiseFloorArcmin && altSteps != 0)
            {
                _stepsPerArcminAlt = altSteps / altReduced;
                altUpdated = true;
            }

            // Probe retry: if first probe didn't produce measurable change, double it.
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
                        ErrorMessage = "Probe steps produced no measurable mount movement. Check serial connection, motor power, and AZ_MAP."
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
}
