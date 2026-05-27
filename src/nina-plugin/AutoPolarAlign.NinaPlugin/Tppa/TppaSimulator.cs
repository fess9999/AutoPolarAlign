using AutoPolarAlign.NinaPlugin.Hardware;

namespace AutoPolarAlign.NinaPlugin.Tppa;

/// <summary>
/// Simulates TPPA measurements using real motor positions read from the Arduino.
/// Motors move for real; only the plate-solve result is simulated.
///
/// Uses the firmware's logical AZ and ALT positions directly — no knowledge of
/// AZ_MAP or raw stepper geometry required. The "true" steps/arcmin values are
/// unknown to the alignment algorithm; setting them differently from the initial
/// guess exercises the adaptive coefficient-learning logic.
/// </summary>
public sealed class TppaSimulator : ITppaClient
{
    private readonly IApaSerial _serial;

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

    // ── Internal state ────────────────────────────────────────────────────────
    private double _azError;
    private double _altError;
    private long   _lastAz, _lastAlt;
    private bool   _initialized;
    private readonly Random _rng = new();

    public event Action<TppaProgressEvent>? ProgressReceived;

    public TppaSimulator(IApaSerial serial)
    {
        _serial = serial;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        // Read starting logical positions — reference baseline for delta calculation.
        (_lastAz, _lastAlt) = await _serial.ReadPositionsAsync(ct);
        _azError  = InitialAzErrorArcmin;
        _altError = InitialAltErrorArcmin;
        _initialized = true;
    }

    public async Task<TppaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!_initialized) throw new InvalidOperationException("Call ConnectAsync first.");

        // Simulate plate-solving latency with progress events.
        ProgressReceived?.Invoke(new TppaProgressEvent { Status = "[SIM] Plate solving…", Progress = 0.0 });
        await Task.Delay(PlateSolveDelayMs / 2, ct);
        ProgressReceived?.Invoke(new TppaProgressEvent { Status = "[SIM] Computing error…", Progress = 0.5 });
        await Task.Delay(PlateSolveDelayMs / 2, ct);

        // Read firmware logical positions — approach and backlash excluded by firmware.
        var (az, alt) = await _serial.ReadPositionsAsync(ct);

        long dAz  = az  - _lastAz;
        long dAlt = alt - _lastAlt;

        // Update simulated polar error using ground-truth scale factors.
        // Sign convention:
        //   positive dAz  = L move → reduces positive (L) azimuth error
        //   positive dAlt = UP move → reduces positive (UP) altitude error
        _azError  -= dAz  / TrueStepsPerArcminAz  + Noise();
        _altError -= dAlt / TrueStepsPerArcminAlt + Noise();

        // Keep a tiny noise floor so magnitudes are never exactly zero.
        if (Math.Abs(_azError)  < 0.001) _azError  = 0.001 * Math.Sign(_azError  == 0 ? 1 : _azError);
        if (Math.Abs(_altError) < 0.001) _altError = 0.001 * Math.Sign(_altError == 0 ? 1 : _altError);

        _lastAz  = az;
        _lastAlt = alt;

        double azMag  = Math.Abs(Math.Round(_azError,  2));
        double altMag = Math.Abs(Math.Round(_altError, 2));

        var result = new TppaResult
        {
            AzimuthError  = azMag,
            AltitudeError = altMag,
            TotalError    = Math.Round(Math.Sqrt(azMag * azMag + altMag * altMag), 2),
            AzDirection   = _azError  >= 0 ? "L" : "R",
            AltDirection  = _altError >= 0 ? "UP" : "DOWN",
        };

        ProgressReceived?.Invoke(new TppaProgressEvent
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
