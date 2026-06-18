using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Tests for TppaSimulator: verifies the error model sign conventions and
/// convergence behaviour with zero noise.
/// </summary>
public class TppaSimulatorTests
{
    private const double TrueAz  = 200.0;   // steps per arcminute (ground truth)
    private const double TrueAlt = 150.0;

    private static TppaSimulator MakeSim(FakeApaSerial serial,
        double initAz = 3.0, double initAlt = 2.0) => new(serial)
    {
        InitialAzErrorArcmin   = initAz,
        InitialAltErrorArcmin  = initAlt,
        TrueStepsPerArcminAz   = TrueAz,
        TrueStepsPerArcminAlt  = TrueAlt,
        NoiseArcmin            = 0.0,     // no noise — deterministic tests
        PlateSolveDelayMs      = 0,
    };

    /// <summary>
    /// Reads the next measurement from the simulator's Messages stream.
    /// For the simulator there is no WS ack — StartAlignmentAsync is a no-op,
    /// so we consume Messages directly.
    /// </summary>
    private static async Task<TppaResult> MeasureAsync(
        TppaSimulator sim, CancellationToken ct = default)
    {
        await foreach (var msg in sim.Messages.WithCancellation(ct))
        {
            if (msg is TppaAlignmentResponse r)
                return TppaResult.From(r);
        }
        throw new InvalidOperationException("Simulator stream ended without alignment result.");
    }

    // ── AZ sign convention ────────────────────────────────────────────────────

    [Fact]
    public async Task AzMoveL_WhenPositiveAzError_ReducesError()
    {
        // Positive azError → AzDirection = "L".
        // MOVE AZ L N → FakeApaSerial: AzPos += N → dAz = +N → _azError decreases.
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 3.0);
        await sim.ConnectAsync();

        var before = await MeasureAsync(sim);
        Assert.Equal("L", before.AzDirection);

        await serial.MoveAzAsync("L", (long)(1.0 * TrueAz), CancellationToken.None);
        var after = await MeasureAsync(sim);

        Assert.True(after.AzimuthError < before.AzimuthError,
            $"Expected AZ error to decrease after L move: {before.AzimuthError:F3} → {after.AzimuthError:F3}");
    }

    [Fact]
    public async Task AzMoveR_WhenNegativeAzError_ReducesError()
    {
        // Seed a negative azError by moving R past zero, then verify R corrects it.
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 1.0);
        await sim.ConnectAsync();

        // Overshoot: move L by 2 arcmin → azError becomes negative → needs R
        await serial.MoveAzAsync("L", (long)(2.0 * TrueAz), CancellationToken.None);
        var before = await MeasureAsync(sim);
        Assert.Equal("R", before.AzDirection);

        await serial.MoveAzAsync("R", (long)(before.AzimuthError * TrueAz), CancellationToken.None);
        var after = await MeasureAsync(sim);

        Assert.True(after.AzimuthError < before.AzimuthError,
            $"Expected AZ error to decrease after R move: {before.AzimuthError:F3} → {after.AzimuthError:F3}");
    }

    // ── ALT sign convention ───────────────────────────────────────────────────

    [Fact]
    public async Task AltMoveDown_WhenPositiveAltError_ReducesError()
    {
        // Positive altError → AltDirection = "DOWN" (real TPPA convention).
        // MOVE ALT DOWN N → FakeApaSerial: AltPos -= N → dAlt = -N → _altError decreases.
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAlt: 2.0);
        await sim.ConnectAsync();

        var before = await MeasureAsync(sim);
        Assert.Equal("DOWN", before.AltDirection);

        await serial.MoveAltAsync("DOWN", (long)(1.0 * TrueAlt), CancellationToken.None);
        var after = await MeasureAsync(sim);

        Assert.True(after.AltitudeError < before.AltitudeError,
            $"Expected ALT error to decrease after DOWN move: {before.AltitudeError:F3} → {after.AltitudeError:F3}");
    }

    [Fact]
    public async Task AltMoveUp_WhenNegativeAltError_ReducesError()
    {
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAlt: 1.0);
        await sim.ConnectAsync();

        // Overshoot DOWN → altError becomes negative → needs UP
        await serial.MoveAltAsync("DOWN", (long)(2.0 * TrueAlt), CancellationToken.None);
        var before = await MeasureAsync(sim);
        Assert.Equal("UP", before.AltDirection);

        await serial.MoveAltAsync("UP", (long)(before.AltitudeError * TrueAlt), CancellationToken.None);
        var after = await MeasureAsync(sim);

        Assert.True(after.AltitudeError < before.AltitudeError,
            $"Expected ALT error to decrease after UP move: {before.AltitudeError:F3} → {after.AltitudeError:F3}");
    }

    // ── Proportionality ───────────────────────────────────────────────────────

    [Fact]
    public async Task FullCorrection_SingleMove_DrivesErrorToNearZero()
    {
        // Moving exactly errorArcmin × TrueSteps/arcmin steps should reduce error to ~0.
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 3.0, initAlt: 2.0);
        await sim.ConnectAsync();

        var first = await MeasureAsync(sim);

        await serial.MoveBothAsync(
            first.AzDirection,  (long)(first.AzimuthError  * TrueAz),
            first.AltDirection, (long)(first.AltitudeError * TrueAlt),
            CancellationToken.None);

        var second = await MeasureAsync(sim);

        Assert.True(second.AzimuthError  < 0.001, $"AZ residual: {second.AzimuthError:F4}");
        Assert.True(second.AltitudeError < 0.001, $"ALT residual: {second.AltitudeError:F4}");
    }

    [Fact]
    public async Task PartialCorrection_ReducesErrorProportionally()
    {
        // Moving half the required steps should halve the error (no noise).
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 4.0, initAlt: 0.0);
        await sim.ConnectAsync();

        var first = await MeasureAsync(sim);
        double halfSteps = first.AzimuthError * TrueAz / 2.0;

        await serial.MoveAzAsync(first.AzDirection, (long)halfSteps, CancellationToken.None);
        var second = await MeasureAsync(sim);

        // Expect ~half the original error (within 1% for integer step rounding)
        double expected = first.AzimuthError / 2.0;
        Assert.InRange(second.AzimuthError, expected * 0.99, expected * 1.01);
    }

    // ── Direction reporting ───────────────────────────────────────────────────

    [Fact]
    public async Task Direction_PositiveAzError_ReportsL()
    {
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 1.0, initAlt: 0.0);
        await sim.ConnectAsync();

        var result = await MeasureAsync(sim);

        Assert.Equal("L", result.AzDirection);
    }

    [Fact]
    public async Task Direction_PositiveAltError_ReportsDown()
    {
        var serial = new FakeApaSerial();
        var sim    = MakeSim(serial, initAz: 0.0, initAlt: 1.0);
        await sim.ConnectAsync();

        var result = await MeasureAsync(sim);

        Assert.Equal("DOWN", result.AltDirection);
    }
}
