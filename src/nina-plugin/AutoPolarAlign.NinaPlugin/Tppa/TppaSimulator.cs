using System.Runtime.CompilerServices;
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

    private TppaStatus _status = TppaStatus.Stopped;
    public  TppaStatus  Status => _status;

    public event Action<TppaStatus>?           StatusChanged;
    public event Action<TppaProgressResponse>? ProgressReceived;

    private void SetStatus(TppaStatus status)
    {
        if (_status == status) return;
        _status = status;
        StatusChanged?.Invoke(status);
    }

    public TppaSimulator(IApaSerial serial)
    {
        _serial = serial;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        (_lastAz, _lastAlt) = await _serial.ReadPositionsAsync(ct);
        _azError  = InitialAzErrorArcmin;
        _altError = InitialAltErrorArcmin;
        _initialized = true;
    }

    // ── Message stream ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public IAsyncEnumerable<TppaWsResponse> Messages => SimulateMessagesAsync();

    private async IAsyncEnumerable<TppaWsResponse> SimulateMessagesAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        if (!_initialized) throw new InvalidOperationException("Call ConnectAsync first.");

        while (true)
        {
            var p1 = new TppaProgressResponse { Status = "[SIM] Plate solving…",  Progress = 0.0 };
            SetStatus(TppaStatus.InProgress);
            ProgressReceived?.Invoke(p1);
            yield return p1;

            await Task.Delay(PlateSolveDelayMs / 2, ct);

            var p2 = new TppaProgressResponse { Status = "[SIM] Computing error…", Progress = 0.5 };
            ProgressReceived?.Invoke(p2);
            yield return p2;

            await Task.Delay(PlateSolveDelayMs / 2, ct);

            // Read firmware logical positions — approach and backlash excluded by firmware.
            var (az, alt) = await _serial.ReadPositionsAsync(ct);

            long dAz  = az  - _lastAz;
            long dAlt = alt - _lastAlt;

            // Sign convention (matches TppaResult.From / real TPPA API):
            //   positive dAz  = L move  → reduces positive (L) azimuth error
            //   positive dAlt = UP move → increases positive (DOWN) altitude error
            //     i.e. positive altError needs a DOWN correction (negative dAlt)
            // Motor correction applied to true state — noise only at output so it doesn't
            // accumulate between consecutive measurements of the same position.
            _azError  -= dAz  / TrueStepsPerArcminAz;
            _altError += dAlt / TrueStepsPerArcminAlt;

            // Keep a tiny noise floor so magnitudes are never exactly zero.
            if (Math.Abs(_azError)  < 0.001) _azError  = 0.001 * Math.Sign(_azError  == 0 ? 1 : _azError);
            if (Math.Abs(_altError) < 0.001) _altError = 0.001 * Math.Sign(_altError == 0 ? 1 : _altError);

            _lastAz  = az;
            _lastAlt = alt;

            double signedAz  = Math.Round(_azError  + Noise(), 2);
            double signedAlt = Math.Round(_altError + Noise(), 2);

            SetStatus(TppaStatus.Measuring);
            var p3 = new TppaProgressResponse
            {
                Status   = $"[SIM] AZ={Dms.Format(Math.Abs(signedAz))}  ALT={Dms.Format(Math.Abs(signedAlt))}",
                Progress = 1.0,
            };
            ProgressReceived?.Invoke(p3);
            yield return p3;

            yield return new TppaAlignmentResponse
            {
                AzimuthError  = signedAz,
                AltitudeError = signedAlt,
                TotalError    = Math.Round(Math.Sqrt(signedAz * signedAz + signedAlt * signedAlt), 2),
            };
        }
    }

    // ── Run one alignment ─────────────────────────────────────────────────────

    /// <summary>
    /// Validates that the simulator has been connected.
    /// The measurement result (progress events + alignment response) flows through
    /// <see cref="Messages"/> for the caller to consume.
    /// </summary>
    public Task StartAlignmentAsync(CancellationToken ct)
    {
        if (!_initialized) throw new InvalidOperationException("Call ConnectAsync first.");
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct = default)
    {
        SetStatus(TppaStatus.Stopped);
        return Task.CompletedTask;
    }

    public void DrainMessages() { }  // no buffering in simulator
    public bool SuppressLog { get; set; }  // no-op — simulator never logs plate-solve failures

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private double Noise() => ((_rng.NextDouble() * 2) - 1) * NoiseArcmin;
}
