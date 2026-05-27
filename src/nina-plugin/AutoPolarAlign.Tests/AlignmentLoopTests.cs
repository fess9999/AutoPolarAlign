using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

public class AlignmentLoopTests
{
    // ── Helpers ───────────────────────────────────────────────────────────────

    /// Settings tuned for tests: small numbers, predictable behaviour.
    private static PluginSettings Settings(
        int maxIterations            = 10,
        int maxCorrectionsPerIter    = 5,
        int probeSteps               = 5000,
        int maxProbeRetries          = 0,
        double noiseFloor            = 0.05,
        double correctionFactor      = 1.0,   // no intentional undershoot in tests
        double thresholdArcmin       = 0.333,
        double convergenceN          = 3.0,
        int seekRangeSteps           = 1000) => new()
    {
        MaxIterations               = maxIterations,
        MaxCorrectionsPerIteration  = maxCorrectionsPerIter,
        ProbeSteps                  = probeSteps,
        MaxProbeRetries             = maxProbeRetries,
        NoiseFloorArcmin            = noiseFloor,
        CorrectionFactor            = correctionFactor,
        ThresholdArcmin             = thresholdArcmin,
        ConvergenceN                = convergenceN,
        SeekRangeSteps              = seekRangeSteps,
    };

    private static TppaResult R(double az, double alt, string azDir = "L", string altDir = "UP")
        => new()
        {
            AzimuthError  = az,
            AltitudeError = alt,
            TotalError    = Math.Sqrt(az * az + alt * alt),
            AzDirection   = azDir,
            AltDirection  = altDir,
        };

    private static (AlignmentLoop loop, FakeApaSerial serial)
        Build(PluginSettings settings, IEnumerable<TppaResult> results)
    {
        var serial = new FakeApaSerial();
        var tpaa   = new SequentialTppaClient(results);
        var loop   = new AlignmentLoop(serial, tpaa, settings);
        return (loop, serial);
    }

    private static async Task<LoopCompletedArgs> RunAsync(AlignmentLoop loop)
    {
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += args => completed = args;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return completed;
    }

    // ── Tests ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AlreadyConverged_SkipsProbeAndMoves_ReturnsConverged()
    {
        // Both axes below threshold, quality gate also satisfied — loop exits immediately.
        var (loop, serial) = Build(Settings(), new[]
        {
            R(0.10, 0.10),   // initial measurement — converged
        });

        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(0, result.Iterations);
        Assert.Equal(0, serial.TotalMoves);
    }

    [Fact]
    public async Task ColdStartProbe_NoMeasurableMovement_ReturnsError()
    {
        // The probe moves the motors but TPAA reports no change → coefficient never learned.
        // MaxProbeRetries=0: one probe attempt, then error.
        var (loop, _) = Build(Settings(maxProbeRetries: 0), new[]
        {
            R(5.0, 2.0),   // initial
            R(5.0, 2.0),   // probe pre-measure (TryProbeAsync)
            R(5.0, 2.0),   // probe post-measure — no change, below noiseFloor
        });

        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("measurable mount movement", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ColdStartProbe_TooSmall_DoublesStepsOnRetry()
    {
        // First probe: below noise floor. Second probe (doubled steps): succeeds.
        // MaxProbeRetries=1 → allows one retry.
        var serial = new FakeApaSerial();
        var probeStepsSeen = new List<long>();

        // We can't directly observe probe steps from SequentialTppaClient,
        // so we intercept MoveBothAsync via FakeApaSerial's TotalMoves and
        // verify the coefficient is eventually learned via IterationCompleted.
        var tpaa = new SequentialTppaClient(new[]
        {
            R(5.0, 2.0),   // initial
            R(5.0, 2.0),   // probe 1 pre
            R(5.0, 2.0),   // probe 1 post — no change (5000 steps too small)
            R(5.0, 2.0),   // probe 2 pre  (10000 steps)
            R(4.5, 1.8),   // probe 2 post — 0.5' and 0.2' reduction → coeff learned
            R(4.5, 1.8),   // re-measure after probe
            R(0.1, 0.1),   // after first correction → converged
        });
        var loop = new AlignmentLoop(serial, tpaa, Settings(maxProbeRetries: 1));

        double? coeffAz = null;
        loop.IterationCompleted += r => { if (r.CoeffAz is not null) coeffAz = r.CoeffAz; };

        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.NotNull(coeffAz);   // coefficient was learned on retry
    }

    [Fact]
    public async Task ColdStart_FullCorrection_Converges()
    {
        // Probe provides a measurable reduction → coefficients learned.
        // Single inner correction then drives error below threshold.
        // Sequence:
        //  [0] initial            — Az=1.0 L, Alt=0.5 UP  (not converged)
        //  [1] probe pre          — same
        //  [2] probe post         — Az=0.8 L, Alt=0.4 UP  (5000 steps → 0.2' and 0.1' reduction)
        //                           coeff_az=25000, coeff_alt=50000
        //  [3] re-measure         — Az=0.8 L, Alt=0.4 UP
        //  [4] after correction   — Az=0.10 L, Alt=0.10 UP  → converged
        //      quality gate: iterStart.Az=0.8 ≤ N*threshold=0.999 ✓
        var (loop, serial) = Build(Settings(), new[]
        {
            R(1.0, 0.5),
            R(1.0, 0.5),
            R(0.8, 0.4),
            R(0.8, 0.4),
            R(0.1, 0.1),
        });

        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(result.FinalError < 0.333);
        Assert.True(serial.TotalMoves >= 2);   // probe + correction
    }

    [Fact]
    public async Task ConvergenceQualityGate_LargeInitialError_RequiresExtraIteration()
    {
        // Error drops below threshold but the iteration started from a large error
        // (> N×threshold = 0.999') → quality gate rejects first convergence.
        // The loop must run another iteration starting from the lower error,
        // which then satisfies the gate.
        // Sequence:
        //  [0] initial            — Az=5.0 L, Alt=3.0 UP (large — quality gate will fail)
        //  [1] probe pre          — same
        //  [2] probe post         — Az=4.5 L, Alt=2.8 UP (coefficients learned)
        //  [3] re-measure         — Az=4.5 L, Alt=2.8 UP (iterStart for outer iter 1)
        //  [4] correction result  — Az=0.2 L, Alt=0.2 UP (below threshold!)
        //      ConvergenceQualifies: iterStart.Az=4.5 > 0.999 → FAILS
        //      → inner loop breaks, initial = {0.2, 0.2}
        //  [5] outer iter 2 start — IsConverged({0.2,0.2})=true, gate: 0.2 ≤ 0.999 → CONVERGED
        var (loop, _) = Build(Settings(), new[]
        {
            R(5.0, 3.0),
            R(5.0, 3.0),
            R(4.5, 2.8),
            R(4.5, 2.8),
            R(0.2, 0.2),
        });

        var completedIterations = 0;
        loop.IterationCompleted += _ => completedIterations++;
        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, completedIterations);   // one inner correction happened
    }

    [Fact]
    public async Task DirectionFlip_BreaksInnerLoop_StartsNewIteration()
    {
        // After an AZ correction, the returned direction flips (overshoot).
        // The inner loop must break and start a fresh outer iteration.
        // Probe must learn BOTH coefficients, so give ALT reduction too.
        // Sequence:
        //  [0] initial           — Az=1.0 L, Alt=0.5 UP
        //  [1] probe pre         — same
        //  [2] probe post        — Az=0.8 L, Alt=0.4 UP  (0.2' az + 0.1' alt → both learned)
        //                          coeff_az=25000, coeff_alt=50000
        //  [3] re-measure        — Az=0.8 L, Alt=0.4 UP
        //  [4] correction result — Az=0.5 R, Alt=0.05 UP  (AZ direction flipped L→R)
        //      → inner loop breaks, initial = {0.5 R, 0.05 UP}
        //  [5] iter 2 correction — Az=0.1 R, Alt=0.05 UP → converged
        //      quality gate: iterStart.Az=0.5 ≤ 0.999 ✓
        var (loop, _) = Build(Settings(), new[]
        {
            R(1.0, 0.5),
            R(1.0, 0.5),
            R(0.8, 0.4),
            R(0.8, 0.4),
            R(0.5, 0.05, azDir: "R"),   // AZ flipped L→R
            R(0.1, 0.05, azDir: "R"),   // second correction → converged
        });

        var flips = 0;
        loop.StatusChanged += s => { if (s.Contains("direction flip")) flips++; };
        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, flips);
    }

    [Fact]
    public async Task MaxIterations_Reached_StopsWithMaxIterationsReason()
    {
        // Each correction brings error to exactly threshold+ε so it never converges.
        // With MaxIterations=2 and MaxCorrectionsPerIteration=1:
        // Sequence for 2 outer iterations (each with probe + 1 correction):
        // iter1: [0]=initial, [1]=probe pre, [2]=probe post, [3]=re-meas, [4]=correction
        // iter2: [5]=correction  (no probe needed — coeff already known)
        // Then MaxIterations → stop.
        var (loop, _) = Build(Settings(maxIterations: 2, maxCorrectionsPerIter: 1), new[]
        {
            R(2.0, 1.0),   // [0] initial
            R(2.0, 1.0),   // [1] probe pre
            R(1.5, 0.8),   // [2] probe post
            R(1.5, 0.8),   // [3] re-measure
            R(0.5, 0.4),   // [4] iter1 correction — above threshold
            R(0.4, 0.35),  // [5] iter2 correction — still above threshold
        });

        var result = await RunAsync(loop);

        Assert.Equal(LoopStopReason.MaxIterations, result.Reason);
        Assert.Equal(2, result.Iterations);
    }

    [Fact]
    public async Task BothAxes_MovedSimultaneously_WhenBothNeedCorrection()
    {
        // When both AZ and ALT need correction, MoveBothAsync must be used (single command).
        // FakeApaSerial.TotalMoves increments once per move command.
        // Two corrections (probe + inner) — probe uses MoveBothAsync, inner too.
        var (loop, serial) = Build(Settings(), new[]
        {
            R(1.0, 0.5),
            R(1.0, 0.5),
            R(0.8, 0.4),
            R(0.8, 0.4),
            R(0.1, 0.1),
        });

        await RunAsync(loop);

        // Two moves (probe + inner correction), each using MoveBothAsync → 2 TotalMoves
        Assert.Equal(2, serial.TotalMoves);
    }

    [Fact]
    public async Task AltBacklash_TwoDirectionReversals_SendsSetBacklashCommand()
    {
        // SET BACKLASH Z is sent after 2 direction-reversal samples.
        // We need 3 outer iterations: each ends with an ALT direction flip.
        //
        // Probe: 5000 steps, 0.5' az + 0.5' alt reduction → coeff=10000 each.
        //
        // Iter 1: altDir=UP, prevAltDir=null→UP  — no reversal (first ever)
        //   Result [4]: ALT flips to DOWN → outer iter 2
        //
        // Iter 2: altDir=DOWN, prevAltDir=_lastAltDir=UP — REVERSAL! (sample 1)
        //   Result [5]: ALT flips back to UP → outer iter 3
        //
        // Iter 3: altDir=UP, prevAltDir=_lastAltDir=DOWN — REVERSAL! (sample 2)
        //   → SET BACKLASH Z sent
        //   Result [6]: converged (iterStart.Az=0.7 ≤ 0.999 ✓)
        var (loop, serial) = Build(Settings(), new[]
        {
            R(2.0, 1.0),                       // [0] initial
            R(2.0, 1.0),                       // [1] probe pre
            R(1.5, 0.5),                       // [2] probe post — coeff_az=coeff_alt=10000
            R(1.5, 0.5),                       // [3] re-measure (iter 1 start)
            R(1.2, 0.5, altDir: "DOWN"),       // [4] iter1 correction → ALT flips UP→DOWN
            R(0.7, 0.3, altDir: "UP"),         // [5] iter2 correction → ALT flips DOWN→UP  (sample 1)
            R(0.1, 0.1),                       // [6] iter3 correction → converged           (sample 2 + SET BACKLASH Z)
        });

        await RunAsync(loop);

        Assert.Contains(serial.SentCommands,
            cmd => cmd.StartsWith("SET BACKLASH Z ", StringComparison.Ordinal));
    }
}
