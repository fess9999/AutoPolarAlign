using AutoPolarAlign.NinaPlugin.Hardware;

namespace AutoPolarAlign.NinaPlugin.Tpaa;

/// <summary>
/// Simulates TPAA measurements using real motor positions read from the Arduino.
/// Motors move for real; only the plate-solve result is simulated.
///
/// The "true" steps/arcmin values are unknown to the alignment algorithm —
/// the algorithm must discover them adaptively. Setting them to values
/// different from the initial guess exercises the learning logic.
/// </summary>
public sealed class TpaaSimulator : ITpaaClient
{
    private readonly ApaSerial _serial;

    // ── Configurable simulation parameters ───────────────────────────────────
    public double InitialAzErrorArcmin  { get; set; } = 5.0;
    public double InitialAltErrorArcmin { get; set; } = 2.0;

    // "Ground truth" that the algorithm must discover. Set intentionally
    // different from the algorithm's initial guess to test coefficient learning.
    public double TrueStepsPerArcminAz  { get; set; } = 230.0;
    public double TrueStepsPerArcminAlt { get; set; } = 180.0;

    // Simulates plate-solving measurement noise (arcmin, ±)
    public double NoiseArcmin { get; set; } = 0.08;

    // Simulates plate-solving duration
    public int PlateSolveDelayMs { get; set; } = 500;

    // AZ map (must match Arduino config so error direction is correct)
    public int AzMapX { get; set; } = 1;

    // ── Internal state ────────────────────────────────────────────────────────
    private double _azError;
    private double _altError;
    private long   _lastX, _lastY, _lastZ;
    private bool   _initialized;
    private readonly Random _rng = new();

    public event Action<TpaaProgressEvent>? ProgressReceived;

    public TpaaSimulator(ApaSerial serial)
    {
        _serial = serial;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        // Read starting motor positions — these are the reference for delta calculation.
        (_lastX, _lastY, _lastZ) = await _serial.ReadPositionsAsync(ct);
        _azError  = InitialAzErrorArcmin;
        _altError = InitialAltErrorArcmin;
        _initialized = true;
    }

    public async Task<TpaaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!_initialized) throw new InvalidOperationException("Call ConnectAsync first.");

        // Simulate plate-solving latency with progress events.
        ProgressReceived?.Invoke(new TpaaProgressEvent { Status = "[SIM] Plate solving…", Progress = 0.0 });
        await Task.Delay(PlateSolveDelayMs / 2, ct);
        ProgressReceived?.Invoke(new TpaaProgressEvent { Status = "[SIM] Computing error…", Progress = 0.5 });
        await Task.Delay(PlateSolveDelayMs / 2, ct);

        // Read actual motor positions — the Arduino moved these for real.
        var (x, y, z) = await _serial.ReadPositionsAsync(ct);

        // Compute net motor deltas since last measurement.
        long dX = x - _lastX;
        long dY = y - _lastY;
        long dZ = z - _lastZ;

        // Net AZ effect: with azMapX=+1, azMapY=-1 → X contributes +, Y contributes -
        // (same formula used in firmware: MOVE AZ applies X*azMapX and Y*azMapY)
        double effectiveAzSteps  = dX * AzMapX - dY * AzMapX;   // = (dX - dY) when azMapX=1
        double effectiveAltSteps = dZ;

        // Update simulated polar error.
        _azError  -= effectiveAzSteps  / TrueStepsPerArcminAz  + Noise();
        _altError -= effectiveAltSteps / TrueStepsPerArcminAlt + Noise();

        // TPAA always reports positive magnitudes.
        _azError  = Math.Max(0.01, Math.Abs(_azError));
        _altError = Math.Max(0.01, Math.Abs(_altError));

        _lastX = x;
        _lastY = y;
        _lastZ = z;

        var result = new TpaaResult
        {
            AzimuthError  = Math.Round(_azError,  2),
            AltitudeError = Math.Round(_altError, 2),
            TotalError    = Math.Round(Math.Sqrt(_azError * _azError + _altError * _altError), 2)
        };

        ProgressReceived?.Invoke(new TpaaProgressEvent
        {
            Status   = $"[SIM] AZ={result.AzimuthError:F2}'  ALT={result.AltitudeError:F2}'",
            Progress = 1.0
        });

        return result;
    }

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private double Noise() => ((_rng.NextDouble() * 2) - 1) * NoiseArcmin;
}
