using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

// Both test classes drive the real %LocalAppData% settings.json (PluginSettings has a
// hard-coded path), so they must not run in parallel with each other.
[Collection("SettingsFile")]
public class AlignmentLoopTests
{
    // ── Shared settings (alg2) ────────────────────────────────────────────────
    //
    //  levels = 20" 60" 600"  →  0.333'  1.0'  10.0'
    //
    //      band 1 : err < 0.333'              converged
    //      band 2 : 0.333' ≤ err < 1.0'       target 0.333'
    //      band 3 : 1.0'   ≤ err < 10.0'      target 1.0',  skips below 0.333'
    //      band 4 : err ≥ 10.0'               target 10.0', skips below 1.0'   (unbounded)
    //
    //  aggressiveness = 100 by default, so a correction aims at the whole remaining
    //  error and the scripted readings alone decide where it lands. Tests that assert
    //  exact step counts set it explicitly.

    private static readonly int[] TestLevels = { 20, 60, 600 };

    private static PluginSettings S(
        int    maxIterations         = 10,
        int    maxCorrectionsPerIter = 5,
        int    probeSteps            = 5000,
        int[]? levelsArcsec          = null,
        int    aggressivenessPercent = 100,
        int    postMoveSkip          = 0) => new()   // 0: these scripts give one result per measurement; see PostMoveReadTests
    {
        MaxIterations              = maxIterations,
        MaxCorrectionsPerIteration = maxCorrectionsPerIter,
        ProbeSteps                 = probeSteps,
        LevelsArcsec               = new List<int>(levelsArcsec ?? TestLevels),
        AggressivenessPercent      = aggressivenessPercent,
        PostMoveResultsToSkip      = postMoveSkip,
        PostMoveSettleReads        = 0,
    };

    // Shorthand for building a TppaResult.
    private static TppaResult R(double az, double alt,
        string azDir = "L", string altDir = "UP") => new()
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
        var tppa   = new SequentialTppaClient(results);
        var loop   = new AlignmentLoop(serial, tppa, settings);
        return (loop, serial);
    }

    private static async Task<LoopCompletedArgs> RunLoop(AlignmentLoop loop)
    {
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += args => completed = args;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return completed;
    }

    // ── Helpers for status inspection ─────────────────────────────────────────

    private static (List<string> log, AlignmentLoop loop, FakeApaSerial serial)
        BuildLogged(PluginSettings settings, IEnumerable<TppaResult> results)
    {
        var log  = new List<string>();
        var (loop, serial) = Build(settings, results);
        loop.StatusChanged += log.Add;
        return (log, loop, serial);
    }

    private static bool LogContains(List<string> log, string fragment)
        => log.Any(s => s.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    // Counts readings, which is how a test tells "converged on this correction" from
    // "went round again and converged at the next iteration's gate" — both report the
    // same Iterations number.
    private static List<MeasurementInfo> Readings(AlignmentLoop loop)
    {
        var m = new List<MeasurementInfo>();
        loop.MeasurementReceived += r => m.Add(r);
        return m;
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 1. ALREADY CONVERGED (rule 6, initial-reading path)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AlreadyConverged_SkipsProbeAndMoves_ReturnsConverged()
    {
        // Both axes in band 1 at startup — converged on the iteration-start reading
        // alone, no probe, no motor moves.
        var (loop, serial) = Build(S(), new[] { R(0.10, 0.10) });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(0, result.Iterations);
        Assert.Equal(0, serial.TotalMoves);
    }

    [Fact]
    public async Task ConvergedAtStart_PushedOutByTheOtherAxis_RunsAnotherIteration()
    {
        // 2026-10-18 Iter 3: AZ converged at start (19.9"), two ALT pushes moved it to 36.9" and
        // the loop reported Converged at 41.8". The axes are not square — ALT moves push AZ.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.20, 0.80),   // [0] initial — AZ band 1 (converged), ALT band 2
            R(0.50, 0.20),   // [1] 1.1 ALT only — ALT converged, AZ pushed out to band 2
            R(0.10, 0.10),   // [2] iter-2 initial → converged at the gate
        });
        var readings = Readings(loop);

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(3, readings.Count);   // did not stop on [1]
        Assert.True(LogContains(log, "AZ 0' 30.0\" left the converged band"));
    }

    [Fact]
    public async Task ConvergedInCycle_PushedOutByALaterMoveOfTheOtherAxis_RunsAnotherIteration()
    {
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.50, 0.90),   // [0] initial — both band 2
            R(0.20, 0.50),   // [1] 1.1 both — AZ converged, ALT still above 0.333'
            R(0.45, 0.20),   // [2] 1.2 ALT only — ALT converged, AZ back out to band 2
            R(0.10, 0.10),   // [3] iter-2 initial → converged at the gate
        });
        var readings = Readings(loop);

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(4, readings.Count);
        Assert.True(LogContains(log, "left the converged band"));
    }

    [Fact]
    public async Task ConvergedAtStart_StaysInBand1_StillConvergesInCycle()
    {
        var (_, loop, _) = BuildLogged(S(), new[]
        {
            R(0.20, 0.80),   // [0] initial — AZ converged, ALT band 2
            R(0.30, 0.20),   // [1] 1.1 ALT only — AZ drifted but is still below 0.333'
        });
        var readings = Readings(loop);

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, readings.Count);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. FIRST-STEP COEFFICIENT LEARNING (the probe)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Probe_NoMeasurableMovement_ReturnsError()
    {
        // Nothing ever moves, so no axis crosses anything and the inner loop keeps
        // correcting until the scripted readings run out → stream closes → Error.
        var (loop, _) = Build(S(), new[]
        {
            R(5.0, 2.0),   // [0] initial — both band 3, coeffs null → ProbeSteps
            R(5.0, 2.0),   // [1] 1.1 — no change
            R(5.0, 2.0),   // [2] 1.2 — no change; 1.3's measure exhausts the queue
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
    }

    [Fact]
    public async Task Probe_NoMovementThenMovement_LearnsCoefficientAndConverges()
    {
        // First probe moves nothing (below the learn floor), the second does → coefficients
        // learned. Each axis then finishes its band and the run re-measures.
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            R(5.0, 2.0),   // [0] initial: both band 3 → target 1.0'
            R(5.0, 2.0),   // [1] 1.1 — no change → coeff sample skipped (0' < 0.333')
            R(3.5, 0.8),   // [2] 1.2 — az moved 1.5', alt moved 1.2' → coefficients learned.
                           //     ALT crossed 1.0' (and not below 0.333') → done, not converged
            R(0.9, 0.8),   // [3] 1.3 (AZ only) — AZ crossed 1.0' → done. Both done → iteration 2
            R(0.9, 0.8),   // [4] iter-2 initial: both band 2 → target 0.333'
            R(0.1, 0.1),   // [5] 2.1 — both below 0.333' → converged
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        double? coeffAz = null;
        loop.IterationCompleted += r => { if (r.CoeffAz is not null) coeffAz = r.CoeffAz; };

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.NotNull(coeffAz);
    }

    [Fact]
    public async Task Probe_LearnedCoefficientMatchesExpectedArithmetic()
    {
        // Probe: before=R(3.0,2.0), after=R(1.5,0.8), probeSteps=5000
        //   azMoved  = 1.5' → coeff_az  = 5000/1.5 = 3333
        //   altMoved = 1.2' → coeff_alt = 5000/1.2 = 4167
        var (loop, _) = Build(S(), new[]
        {
            R(3.0, 2.0),   // [0] initial: both band 3 → target 1.0'
            R(1.5, 0.8),   // [1] 1.1 probe result — the pair asserted below.
                           //     ALT crossed 1.0' → done; AZ still above it
            R(0.9, 0.8),   // [2] 1.2 (AZ only) — AZ crossed → iteration 2
            R(0.9, 0.8),   // [3] iter-2 initial: both band 2
            R(0.1, 0.1),   // [4] 2.1 → converged
        });

        // First sample only — later corrections add their own and move the median.
        double? coeffAz = null, coeffAlt = null;
        loop.IterationCompleted += r =>
        {
            coeffAz  ??= r.CoeffAz;
            coeffAlt ??= r.CoeffAlt;
        };

        await RunLoop(loop);

        Assert.NotNull(coeffAz);
        Assert.InRange(coeffAz!.Value,  2_500, 4_000);   // probe → 3333
        Assert.NotNull(coeffAlt);
        Assert.InRange(coeffAlt!.Value, 3_500, 5_000);   // probe → 4167
    }

    [Fact]
    public async Task NearAlignedAxis_OnEmptyBuffer_IsNeverProbed()
    {
        // REGRESSION (2026-09-15, pending item 6): with an empty coefficient buffer the old
        // ComputeSteps returned ProbeSteps before it ever looked at the floor, so an axis that
        // was already aligned got the full probe — ALT sat at 0' 9.2" and 15000 steps drove it
        // to 38' 56.7", costing that run and most of the next. Under alg2 such an axis is in
        // band 1, converged at the iteration-start reading, and is never commanded at all.
        var (loop, serial) = Build(S(probeSteps: 15000), new[]
        {
            R(2.0, 0.15),   // [0] initial: AZ band 3 → target 1.0'; ALT band 1 → converged, 0 steps
            R(0.9, 0.15),   // [1] 1.1 (AZ only) — AZ crossed 1.0' → iteration 2
            R(0.9, 0.15),   // [2] iter-2 initial: AZ band 2 → target 0.333'
            R(0.1, 0.15),   // [3] 2.1 (AZ only) — AZ converged; ALT still converged → done
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(0, serial.AltPos);
        Assert.Equal(0, serial.AltOnlyMoves);
        Assert.Equal(0, serial.BothMoves);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. BANDS — rule 5 (correct until the next level down)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TopBand_CorrectsRepeatedlyUntilItCrossesThenRemeasures()
    {
        // The whole point of alg2: several corrections inside ONE TPPA session while the
        // error is large, instead of one correction per ~50 s restart. Two corrections here
        // share iteration 1; only the level crossing ends it.
        var (loop, serial) = Build(S(), new[]
        {
            R(5.0, 4.0),   // [0] initial: both band 3 → target 1.0'
            R(3.0, 2.5),   // [1] 1.1 — neither crossed; stay in the same iteration
            R(0.9, 0.8),   // [2] 1.2 — both crossed 1.0' → done, not converged → iteration 2
            R(0.9, 0.8),   // [3] iter-2 initial: both band 2 → target 0.333'
            R(0.1, 0.1),   // [4] 2.1 → both converged
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(3, corrections);        // 1.1, 1.2, 2.1
        Assert.Equal(2, result.Iterations);  // only two TPPA restarts
    }

    [Fact]
    public async Task BottomBand_ConvergesInInnerLoop()
    {
        // Band 2 on both axes: the target IS the lowest level, so crossing it converges
        // without another iteration (rule 6).
        var (loop, _) = Build(S(), new[]
        {
            R(0.5, 0.4),   // [0] initial: both band 2 → target 0.333'
            R(0.4, 0.3),   // [1] 1.1 — ALT converged; AZ still above
            R(0.1, 0.3),   // [2] 1.2 (AZ only) — AZ converged → run ends
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, corrections);
        Assert.Equal(1, result.Iterations);
    }

    [Fact]
    public async Task MixedBands_EachAxisWorksToItsOwnTarget()
    {
        // AZ starts in band 3 (target 1.0'), ALT in band 2 (target 0.333'). Different
        // targets, one shared inner loop, each finishing when its own level is crossed.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(2.0, 0.5),   // [0] initial: AZ band 3, ALT band 2
            R(1.5, 0.2),   // [1] 1.1 — ALT crossed 0.333' → converged; AZ still above 1.0'
            R(0.9, 0.2),   // [2] 1.2 (AZ only) — AZ crossed 1.0' → done, NOT converged
            R(0.9, 0.2),   // [3] iter-2 initial: AZ band 2, ALT band 1 → both need only AZ
            R(0.2, 0.2),   // [4] 2.1 (AZ only) — AZ converged → run ends
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "crossed"));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. RULE 8 — a skipped level must not grant convergence
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SkippedLevel_DoesNotGrantConvergence()
    {
        // The "lucky correction": one correction takes AZ from band 3 straight past band 2
        // and below the lowest level. Either the reading or the coefficient is wrong, so the
        // run must re-measure rather than declare victory. This is the 2026-09-08 shape, where
        // a run "converged" at 27.3" on a reading that had flipped sign and halved with the
        // mount untouched.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(5.0, 0.1),   // [0] initial: AZ band 3 → target 1.0' (skips below 0.333'); ALT band 1
            R(0.1, 0.1),   // [1] 1.1 — cleared 1.0' but also 0.333' → done, NOT converged
            R(0.1, 0.1),   // [2] iter-2 initial: both band 1 → converged at the gate
        });

        var readings = Readings(loop);
        var result   = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "skipped"));
        // Three readings proves it went round again: converging on [1] would have stopped at two.
        Assert.Equal(3, readings.Count);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. RULE 9 — sign change and upward level crossing
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task SignChange_EndsIterationForThatAxisOnly()
    {
        // AZ overshoots through zero; ALT is untouched by that and keeps correcting in the
        // same iteration. (Under the old code this was a per-axis "lock"; the level rules
        // subsume it — an overshoot has by definition crossed every band below it.)
        var (log, loop, serial) = BuildLogged(S(), new[]
        {
            R(2.0, 2.0),                 // [0] initial: both band 3 → target 1.0'
            R(1.5, 1.5, azDir: "R"),     // [1] 1.1 — AZ changed sign → done. ALT still above 1.0'
            R(1.5, 0.9, azDir: "R"),     // [2] 1.2 (ALT only) — ALT crossed → both done → iteration 2
            R(1.5, 0.9, azDir: "R"),     // [3] iter-2 initial: AZ band 3, ALT band 2
            R(0.9, 0.2, azDir: "R"),     // [4] 2.1 — AZ crossed 1.0'; ALT converged
            R(0.9, 0.2, azDir: "R"),     // [5] iter-3 initial: AZ band 2, ALT band 1
            R(0.2, 0.2, azDir: "R"),     // [6] 3.1 (AZ only) — AZ converged → run ends
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "changed sign"));
        Assert.Equal(1, serial.AltOnlyMoves);   // ALT carried on after AZ was done
    }

    [Fact]
    public async Task SignChange_UsesZeroCrossingFormulaForTheCoefficient()
    {
        // before = 5.0' L, after = 4.0' R → the axis moved 9.0', not 1.0'.
        // Correct: coeff = 5000/(5.0+4.0) = 556. Simple subtraction would give 5000 and the
        // loop would then under-correct by ~9x for the rest of the run.
        var (loop, _) = Build(S(), new[]
        {
            R(5.0, 0.1),                 // [0] initial: AZ band 3; ALT band 1 → converged
            R(4.0, 0.1, azDir: "R"),     // [1] 1.1 — AZ crossed zero → done → iteration 2
            R(4.0, 0.1, azDir: "R"),     // [2] iter-2 initial: AZ band 3
            R(0.9, 0.1, azDir: "R"),     // [3] 2.1 — AZ crossed 1.0' → iteration 3
            R(0.9, 0.1, azDir: "R"),     // [4] iter-3 initial: AZ band 2
            R(0.2, 0.1, azDir: "R"),     // [5] 3.1 — AZ converged → run ends
        });

        double? firstCoeffAz = null;
        loop.IterationCompleted += r => firstCoeffAz ??= r.CoeffAz;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.NotNull(firstCoeffAz);
        Assert.InRange(firstCoeffAz!.Value, 400, 800);   // 556, not 5000
    }

    [Fact]
    public async Task SignChange_BelowLowestLevel_DoesNotConverge()
    {
        // RULE 9 BEATS RULE 6, deliberately. A correction from 0.5' that lands at 0.2' on the
        // OTHER side of zero is below the lowest level, but it got there by overshooting — the
        // one reading least worth trusting. The run spends a restart and certifies it with a
        // fresh 3-point measure instead.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.5, 0.1),                 // [0] initial: AZ band 2 → target 0.333'; ALT band 1
            R(0.2, 0.1, azDir: "R"),     // [1] 1.1 — |0.2'| < 0.333' BUT the sign changed → not converged
            R(0.2, 0.1, azDir: "R"),     // [2] iter-2 initial: both band 1 → converged at the gate
        });

        var readings = Readings(loop);
        var result   = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "changed sign"));
        Assert.Equal(3, readings.Count);   // two would mean it converged on the overshoot
    }

    [Fact]
    public async Task MovedUpALevel_EndsIterationForThatAxis()
    {
        // The error got worse across a level boundary — something is wrong (dead travel
        // releasing, a bad reading), so re-measure rather than push on into it.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.5, 0.1),   // [0] initial: AZ band 2 → target 0.333'; ALT band 1
            R(1.5, 0.1),   // [1] 1.1 — AZ went UP into band 3 → done, not converged
            R(0.4, 0.1),   // [2] iter-2 initial: AZ band 2 again
            R(0.1, 0.1),   // [3] 2.1 — AZ converged → run ends
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "got worse"));
    }

    [Fact]
    public async Task ConvergedAxis_ReadingOutOfBand1_IsNotCorrectedInCycle_ButReMeasured()
    {
        // Until 2026-10-18 the opposite held (live run 2026-09-07 #5.1, 20 m/s wind): a converged,
        // uncommanded axis was never re-judged, so a wandering reading could not drag the run into
        // another pass. Reversed by the user on 2026-10-18 — the axes are not square, so the other
        // axis's moves do push it, and a reading out of band 1 is no longer converged. The cost in
        // wind is an extra iteration. It is still not corrected in-cycle: ALT never moves here.
        var (loop, serial) = Build(S(), new[]
        {
            R(0.9, 0.1),   // [0] initial: AZ band 2 → target 0.333'; ALT band 1 → converged
            R(0.5, 1.5),   // [1] 1.1 (AZ only) — ALT's reading jumps out of band 1 → not converged
            R(0.2, 1.5),   // [2] 1.2 (AZ only) — AZ converged, ALT not → iteration 2
            R(0.1, 0.1),   // [3] iter-2 initial → converged at the gate
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(0, serial.AltPos);
        Assert.Equal(2, serial.AzOnlyMoves);
    }

    [Fact]
    public async Task ConvergedAtGate_PublishesFinalMeasurement_NotJustTheLastCorrection()
    {
        // REGRESSION (reported from the rig 2026-09-08, session_2026-09-08_21-38-03.log): the run
        // converged at 0'21.1" but the dockable kept showing 1'34.4" — the #1.1 in-cycle reading,
        // one measurement stale. A run that converges at the iteration-start gate never follows
        // that winning measurement with an IterationCompleted, so a UI driven only by that event
        // is structurally unable to display the final result. MeasurementReceived closes it.
        var (loop, _) = Build(S(), new[]
        {
            R(1.6, 0.1),   // [0] initial: AZ band 3 → target 1.0'; ALT band 1
            R(0.9, 0.1),   // [1] 1.1 — AZ crossed 1.0' → done, not converged → iteration 2
            R(0.1, 0.1),   // [2] iter-2 initial: both band 1 → converged at the gate
        });

        var measurements = new List<MeasurementInfo>();
        var iterations   = new List<IterationResult>();
        loop.MeasurementReceived += m => measurements.Add(m);
        loop.IterationCompleted  += r => iterations.Add(r);

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);

        // Every reading is published in arrival order, including the one that won.
        Assert.Equal(3, measurements.Count);
        Assert.Equal(0.1, measurements[^1].AzError,  3);
        Assert.Equal(0.1, measurements[^1].AltError, 3);

        // Fresh 3-point reads are flagged as iteration starts (the chart marks them); the
        // in-cycle read after a correction is not.
        Assert.Equal(new[] { (1, true), (1, false), (2, true) },
            measurements.Select(m => (m.Iteration, m.IsIterationStart)).ToArray());

        // …and that reading is one IterationCompleted never carried: its last after-value is the
        // stale 0.9. Without MeasurementReceived the UI has no path to the converged number.
        Assert.Single(iterations);
        Assert.Equal(0.9, iterations[^1].AzErrorAfter, 3);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. STEP ARITHMETIC — one aggressiveness, every band
    // ══════════════════════════════════════════════════════════════════════════
    //
    // These seed Calibration.CoeffSamplesAz/Alt directly (the constructor reads them) instead
    // of running a probe, so the commanded step counts are deterministic.

    [Fact]
    public async Task Aggressiveness_ScalesEveryCorrection()
    {
        // 0.6' × coeff(1000) × 50% = 300 steps per axis. (Under the old design this band was
        // the "precise" one and would have been corrected at 100% × Damper instead.)
        var settings = S(aggressivenessPercent: 50);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(0.6, 0.6),   // [0] initial: both band 2 → target 0.333'
            R(0.1, 0.1),   // [1] 1.1 → both converged
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.BothMoves);
        Assert.Equal(300, serial.AzPos);
        // R(...) altDir defaults to "UP", but SequentialTppaClient round-trips it through a
        // signed raw value and TppaResult.From() re-derives AltDirection using the real
        // (inverted) TPPA convention — so this comes back as "DOWN" and moves AltPos negative.
        Assert.Equal(-300, serial.AltPos);
    }

    [Fact]
    public async Task MixedBands_BothAxesUseTheSameAggressiveness()
    {
        // AZ in band 3, ALT in band 2 — different targets, but the SAME 50%:
        //   AZ  2.0' × 1000 × 50% = 1000 steps
        //   ALT 0.5' × 1000 × 50% =  250 steps
        // The old per-axis branch gave the lower axis 100% × Damper here; alg2 has one rate.
        var settings = S(aggressivenessPercent: 50);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(2.0, 0.5),   // [0] initial: AZ band 3 → target 1.0'; ALT band 2 → target 0.333'
            R(0.9, 0.2),   // [1] 1.1 — AZ crossed 1.0' (not below 0.333'); ALT converged
            R(0.1, 0.1),   // [2] iter-2 initial: both band 1 → converged at the gate
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.BothMoves);
        Assert.Equal(1000, serial.AzPos);
        Assert.Equal(-250, serial.AltPos);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. MOVE DISPATCH
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task OnlyAzNeedsCorrection_AltConverged_UsesMoveAzOnly()
    {
        var (loop, serial) = Build(S(), new[]
        {
            R(3.0, 0.2),   // [0] initial: AZ band 3; ALT band 1 → converged
            R(1.5, 0.2),   // [1] 1.1 — AZ still above 1.0'
            R(0.9, 0.2),   // [2] 1.2 — AZ crossed → iteration 2
            R(0.9, 0.2),   // [3] iter-2 initial: AZ band 2
            R(0.1, 0.2),   // [4] 2.1 — AZ converged → run ends
        });

        await RunLoop(loop);

        Assert.Equal(3, serial.AzOnlyMoves);
        Assert.Equal(0, serial.AltOnlyMoves);
        Assert.Equal(0, serial.BothMoves);
    }

    [Fact]
    public async Task OnlyAltNeedsCorrection_AzConverged_UsesMoveAltOnly()
    {
        var (loop, serial) = Build(S(), new[]
        {
            R(0.2, 3.0),   // [0] initial: ALT band 3; AZ band 1 → converged
            R(0.2, 1.5),   // [1] 1.1
            R(0.2, 0.9),   // [2] 1.2 — ALT crossed → iteration 2
            R(0.2, 0.9),   // [3] iter-2 initial: ALT band 2
            R(0.2, 0.1),   // [4] 2.1 — ALT converged → run ends
        });

        await RunLoop(loop);

        Assert.Equal(0, serial.AzOnlyMoves);
        Assert.Equal(3, serial.AltOnlyMoves);
        Assert.Equal(0, serial.BothMoves);
    }

    [Fact]
    public async Task BothAxes_MovedSimultaneously_WhenBothNeedCorrection()
    {
        var (loop, serial) = Build(S(), new[]
        {
            R(0.9, 0.8),   // [0] initial: both band 2
            R(0.5, 0.4),   // [1] 1.1 — both still above 0.333'
            R(0.1, 0.1),   // [2] 1.2 — both converged
        });

        await RunLoop(loop);

        Assert.Equal(2, serial.BothMoves);
        Assert.Equal(0, serial.AzOnlyMoves);
        Assert.Equal(0, serial.AltOnlyMoves);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 8. INNER / OUTER LOOP CAPS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MultipleInnerCorrections_AllWithinOneOuterIteration()
    {
        var (loop, _) = Build(S(), new[]
        {
            R(0.9, 0.8),   // [0] initial: both band 2 → target 0.333'
            R(0.7, 0.6),   // [1] 1.1
            R(0.5, 0.45),  // [2] 1.2
            R(0.4, 0.35),  // [3] 1.3
            R(0.1, 0.1),   // [4] 1.4 → both converged
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(4, corrections);
        Assert.Equal(1, result.Iterations);   // no restart needed at all
    }

    [Fact]
    public async Task MaxCorrectionsPerIteration_Exceeded_StartsNextOuterIteration()
    {
        var (log, loop, _) = BuildLogged(S(maxCorrectionsPerIter: 2), new[]
        {
            R(0.9, 0.8),   // [0] initial: both band 2
            R(0.8, 0.7),   // [1] 1.1
            R(0.7, 0.6),   // [2] 1.2 — cap reached → iteration 2
            R(0.7, 0.6),   // [3] iter-2 initial
            R(0.1, 0.1),   // [4] 2.1 → converged
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "MaxCorrectionsPerIteration"));
    }

    [Fact]
    public async Task MaxIterations_Reached_ReturnsMaxIterationsReason()
    {
        // Nothing ever crosses its target — the outer cap ends the run.
        var (loop, _) = Build(S(maxIterations: 2, maxCorrectionsPerIter: 1), new[]
        {
            R(5.0, 4.0),   // [0] iter-1 initial: both band 3 → target 1.0'
            R(4.5, 3.5),   // [1] 1.1 — cap → iteration 2
            R(4.5, 3.5),   // [2] iter-2 initial
            R(4.0, 3.0),   // [3] 2.1 — cap → MaxIterations
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.MaxIterations, result.Reason);
        Assert.Equal(2, result.Iterations);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 9. HOME SCREWS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task HomeScrews_CalledOnceAfterConvergence()
    {
        var (loop, serial) = Build(S(), new[] { R(0.1, 0.1) });

        await RunLoop(loop);

        Assert.Equal(1, serial.HomeAzCalls);
    }

    [Fact]
    public async Task HomeScrews_CalledOnceAfterMaxIterations()
    {
        var (loop, serial) = Build(S(maxIterations: 1, maxCorrectionsPerIter: 1), new[]
        {
            R(5.0, 4.0),
            R(4.5, 3.5),
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.MaxIterations, result.Reason);
        Assert.Equal(1, serial.HomeAzCalls);
    }

    [Fact]
    public async Task HomeScrews_NotCalledAfterError()
    {
        // Stream exhaustion → Error exit → HomeAzAsync must NOT be called.
        var (loop, serial) = Build(S(), new[]
        {
            R(5.0, 2.0),
            R(5.0, 2.0),
            R(5.0, 2.0),
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Equal(0, serial.HomeAzCalls);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 10. COEFFICIENT PERSISTENCE AND OUTLIER HANDLING
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Coefficients_PreservedBetweenRuns_NoProbingOnSecondRun()
    {
        // Re-using the same AlignmentLoop instance without ResetAll() skips the cold-start
        // probe on the second run — the coefficients are already known.
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            // ── Run 1 (probe required) ──
            R(0.9, 0.8),   // [0] initial: both band 2
            R(0.5, 0.4),   // [1] 1.1 probe → moved 0.4' each → coefficients learned. BothMoves=1
            R(0.1, 0.1),   // [2] 1.2 → converged. BothMoves=2
            // ── Run 2 (no probe — coefficients preserved) ──
            R(0.9, 0.5),   // [3] initial: both band 2
            R(0.1, 0.1),   // [4] 1.1 (computed steps, not ProbeSteps) → converged. BothMoves=3
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        var run1 = await RunLoop(loop);
        Assert.Equal(LoopStopReason.Converged, run1.Reason);
        int bothAfterRun1 = serial.BothMoves;

        var run2 = await RunLoop(loop);
        Assert.Equal(LoopStopReason.Converged, run2.Reason);
        Assert.Equal(1, serial.BothMoves - bothAfterRun1);
        Assert.Equal(2, serial.HomeAzCalls);   // one HOME AZ per completed run
    }

    [Fact]
    public async Task Coefficients_Reset_ForcesReprobeOnNextRun()
    {
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            // ── Run 1 ──
            R(0.9, 0.8),
            R(0.5, 0.4),   // probe → learns. BothMoves=1
            R(0.1, 0.1),   // converged. BothMoves=2
            // ── Run 2 (after reset — must probe again) ──
            R(0.9, 0.8),
            R(0.5, 0.4),   // probe again. BothMoves=3
            R(0.1, 0.1),   // converged. BothMoves=4
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        await RunLoop(loop);
        int bothAfterRun1 = serial.BothMoves;

        loop.ResetAll();
        await RunLoop(loop);

        Assert.Equal(2, serial.BothMoves - bothAfterRun1);
    }

    [Fact]
    public async Task Coeff_ActiveValueIsMedian_NotMean()
    {
        // Buffer [1000, 1000, 1000, 9000]: median 1000, mean 3000. At 100% aggressiveness the
        // commanded steps read the active coefficient straight back out:
        //   median → 0.6' × 1000 = 600 steps      mean → 0.6' × 3000 = 1800 steps
        var settings = S();
        settings.Calibration.CoeffSamplesAz.AddRange(new[] { 1000.0, 1000.0, 1000.0, 9000.0 });
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(0.6, 0.6),   // [0] initial: both band 2
            R(0.1, 0.1),   // [1] 1.1 → converged
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(600, serial.AzPos);
    }

    [Fact]
    public async Task Coeff_ImplausibleSample_IsRejectedAndBufferUnchanged()
    {
        // The real failure shape: a large commanded move followed by a barely-moved
        // measurement (plate-solve noise on the "before" reading) yields a wildly inflated
        // sample. 10000 steps ÷ 0.5' moved = 20000 st/', 20x the current 1000.
        // ALT: AZ is an affine model since 2026-09-28 and no longer goes through the clamp.
        var settings = S(maxCorrectionsPerIter: 1, aggressivenessPercent: 50);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (log, loop, _) = BuildLogged(settings, new[]
        {
            R(0.1, 20.0),   // [0] initial: ALT band 4 → target 10.0'; AZ band 1
            R(0.1, 19.5),   // [1] 1.1 — 10000 steps moved only 0.5' → c = 20000 → rejected; cap → iteration 2
            R(0.1,  0.1),   // [2] iter-2 initial → converged at the gate
        });

        await RunLoop(loop);

        Assert.Contains(log, m => m.Contains("rejected as an outlier"));
        Assert.Single(settings.Calibration.CoeffSamplesAlt);           // buffer never grew
        Assert.Equal(1000, settings.Calibration.CoeffSamplesAlt[0]);
    }

    [Fact]
    public async Task Coeff_ThreeConsecutiveRejections_ForcesAcceptance()
    {
        // Lock-out escape: if the mechanism genuinely changes, every new sample looks like an
        // outlier. Three rejections in a row and the next one is taken.
        var settings = S(maxCorrectionsPerIter: 1, aggressivenessPercent: 50);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (log, loop, _) = BuildLogged(settings, new[]
        {
            R(0.1, 20.0),   // [0] iter-1 initial
            R(0.1, 19.5),   // [1] c = 10000/0.5 = 20000 → reject #1
            R(0.1, 19.5),   // [2] iter-2 initial
            R(0.1, 19.0),   // [3] c =  9750/0.5 = 19500 → reject #2
            R(0.1, 19.0),   // [4] iter-3 initial
            R(0.1, 18.5),   // [5] c =  9500/0.5 = 19000 → third in a row → accepted
            R(0.1,  0.1),   // [6] iter-4 initial → converged
        });

        await RunLoop(loop);

        Assert.Contains(log, m => m.Contains("rejections in a row"));
        Assert.Equal(2, settings.Calibration.CoeffSamplesAlt.Count);
        Assert.Equal(19000, settings.Calibration.CoeffSamplesAlt[1], 0);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 11. CANCELLATION & MOTOR ERROR
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Cancelled_DuringInnerLoop_PropagatesAndDoesNotHome()
    {
        // Simulates a user clicking Stop mid-correction: the token is cancelled the instant
        // the probe move fires, so the very next measurement throws. AlignmentLoop's catch
        // clauses explicitly exclude OperationCanceledException, so it propagates all the way
        // out of RunAsync — no LoopCompleted fires, and no HomeScrewsAsync call site is reached.
        using var cts = new CancellationTokenSource();
        var serial = new FakeApaSerial { CancelOnMove = cts };
        var tppa = new SequentialTppaClient(new[]
        {
            R(5.0, 3.0),   // [0] initial: both band 3 → a correction fires
            R(4.5, 2.5),   // [1] never reached — cancellation fires before this is dequeued
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.RunAsync(cts.Token));

        Assert.Null(completed);
        Assert.Equal(0, serial.HomeAzCalls);
    }

    [Fact]
    public async Task MotorError_DuringInnerCorrection_ReturnsErrorAndDoesNotHome()
    {
        // Arduino throws (driver fault, serial disconnect) on the move itself — caught by
        // AlignmentLoop's move try/catch → Error exit, HOME AZ must NOT be called.
        var serial = new FakeApaSerial { ThrowOnMove = new InvalidOperationException("driver fault") };
        var tppa   = new SequentialTppaClient(new[]
        {
            R(5.0, 3.0),   // [0] initial: both band 3 → attempts a correction, throws on the move
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("Motor error", result.ErrorMessage);
        Assert.Equal(0, serial.HomeAzCalls);
    }
}
