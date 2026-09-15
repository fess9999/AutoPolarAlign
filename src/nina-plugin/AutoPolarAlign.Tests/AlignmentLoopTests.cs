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
    // ── Shared settings ───────────────────────────────────────────────────────
    //
    //  floor        = 0.333'  (20 arcsec)
    //  ceiling      = 0.999'  (same numeric gate the old convergenceN=3.0 derived,
    //                          now set directly instead of as a Floor multiple)
    //  probeSteps   = 5000
    //  damperPercent = 100    (disabled — isolates Aggressiveness/Ceiling behavior;
    //                          see DamperPercent_* tests for the damper itself)

    private static PluginSettings S(
        int    maxIterations         = 10,
        int    maxCorrectionsPerIter = 5,
        int    probeSteps            = 5000,
        double floorArcmin           = 0.333,
        double ceilingArcmin         = 0.999,
        int    aggressivenessPercent = 50,
        int    damperPercent         = 100,
        int    postMoveSkip          = 0) => new()   // 0: these scripts give one result per measurement; see PostMoveReadTests
    {
        MaxIterations              = maxIterations,
        MaxCorrectionsPerIteration = maxCorrectionsPerIter,
        ProbeSteps                 = probeSteps,
        FloorArcmin                = floorArcmin,
        CeilingArcmin              = ceilingArcmin,
        AggressivenessPercent      = aggressivenessPercent,
        DamperPercent              = damperPercent,
        PostMoveResultsToSkip      = postMoveSkip,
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

    // ══════════════════════════════════════════════════════════════════════════
    // 1. ALREADY-CONVERGED / OUTER GATE
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AlreadyConverged_SkipsProbeAndMoves_ReturnsConverged()
    {
        // Both axes below threshold at startup — outer gate fires on iteration 1,
        // no probe, no motor moves.
        var (loop, serial) = Build(S(), new[] { R(0.10, 0.10) });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(0, result.Iterations);
        Assert.Equal(0, serial.TotalMoves);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 2. PROBE
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Probe_NoMeasurableMovement_ReturnsError()
    {
        // TPPA reports no change after probe → coefficients never learned → error.
        var (loop, _) = Build(S(), new[]
        {
            R(5.0, 2.0),   // [0] initial — not converged, coeffs null → uses ProbeSteps
            R(5.0, 2.0),   // [1] first correction — no change, coeffs still null
            R(5.0, 2.0),   // [2] second correction — queue exhausted → stream closes → error
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
    }

    [Fact]
    public async Task Probe_TooSmall_DoublesStepsOnRetry_Converges()
    {
        // First probe yields no movement (below the 1' learn floor).
        // Second inner step gets a measurable change (≥ 1') → coefficient learned → converges.
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            R(5.0, 2.0),   // [0] initial
            R(5.0, 2.0),   // [1] step 1 post — no change → coeff skipped (0' < 1')
            R(3.5, 0.8),   // [2] step 2 post — azMoved=1.5', altMoved=1.2' → coefficients learned
            R(0.2, 0.1),   // [3] step 3 post — correction; gate fails (AZ iter-start=5.0>0.999)
            R(0.2, 0.1),   // [4] iter-2 initial → gate: both ≤ 0.999 → converge
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        double? coeffAz = null;
        loop.IterationCompleted += r => { if (r.CoeffAz is not null) coeffAz = r.CoeffAz; };

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.NotNull(coeffAz);
    }

    [Fact]
    public async Task Probe_AzCrossesZero_UsesZeroCrossingFormula()
    {
        // AZ direction flips during the iter-1 probe (error crosses zero).
        // Correct formula: azMoved = before + after (NOT before − after).
        // With before=5.0 L and after=4.0 R: correct coeff = 5000/(5.0+4.0) = 556.
        // Wrong formula (subtraction) would give coeff = 5000/(5.0−4.0) = 5000.
        // Iter-1 start is outside the gate, so this single probe step is also where the
        // flip happens; AZ=4.0 is still above threshold → not converged → breaks. Iter-2
        // (still outside gate) then corrects using the learned coefficients; iter-3
        // converges.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(5.0, 2.0),                    // [0] iter-1 initial: outside gate
            R(4.0, 1.0, azDir: "R"),        // [1] iter-1 probe result: AZ flips (L→R) here → coeff_az=5000/(5.0+4.0)=556;
                                             //     coeff_alt=5000/1.0=5000. Not converged (AZ=4.0 above threshold). Breaks.
            R(4.0, 1.0, azDir: "R"),        // [2] iter-2 initial (fresh remeasure): still outside gate
            R(0.2, 0.1, azDir: "R"),        // [3] iter-2 correction: below threshold; gate fails (iter-start AZ=4.0>0.999) → one more pass
            R(0.2, 0.1, azDir: "R"),        // [4] iter-3 initial → converge
        });

        double? coeffAz = null;
        loop.IterationCompleted += r => { if (r.CoeffAz is not null) coeffAz = r.CoeffAz; };

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.NotNull(coeffAz);
        // Zero-crossing formula: coeff ≈ 556. Wrong formula (subtraction) would give ≈ 5000.
        Assert.True(coeffAz < 1200,
            $"CoeffAz={coeffAz:F0} — expected zero-crossing formula (≈556), not simple subtraction (≈5000)");
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 3. CEILING GATE — no direction flip
    // ══════════════════════════════════════════════════════════════════════════
    //
    //  ceiling = 0.999'  (set directly here, matching the old convergenceN=3.0 × 0.333)
    //  The gate fails when ANY iter-start axis error > ceiling.

    [Fact]
    public async Task Ceiling_BothAxesExceedCeiling_RequiresExtraIteration()
    {
        // Iter-1 start (AZ=5.0, ALT=3.0) is outside the gate, so it takes exactly one
        // halfway probe correction then breaks to a fresh iteration. Iter-2 start
        // (AZ=4.5, ALT=2.5) is still outside the gate, so its one correction — using the
        // now-learned coefficients — lands below threshold but gate still fails → one
        // more pass. Iter-3 start is within threshold and gate → converges immediately.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(5.0, 3.0),   // [0] iter-1 initial: outside gate
            R(4.5, 2.5),   // [1] iter-1 probe result: AZ Δ=0.5→coeff=10000, ALT Δ=0.5→coeff=10000; breaks (outside gate)
            R(4.5, 2.5),   // [2] iter-2 initial (fresh remeasure): still outside gate
            R(0.2, 0.2),   // [3] iter-2 correction: below threshold; gate fails (iter-start AZ=4.5>0.999) → one more pass
            R(0.2, 0.2),   // [4] iter-3 initial → IsConverged+gate passes → converge
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, corrections);   // iter-1 probe + iter-2 correction
        Assert.True(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task Ceiling_OnlyAzExceedsCeiling_RequiresExtraIteration()
    {
        // Iter-1 start: AZ=2.0 > 0.999, ALT=0.5 ≤ 0.999 → gate fails (AZ alone is enough).
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(2.0, 0.5),    // [0] iter-1 initial: outside gate (AZ alone exceeds it)
            R(1.5, 0.1),    // [1] iter-1 probe result: AZ Δ=0.5→coeff=10000, ALT Δ=0.4→coeff=12500; not converged; breaks
            R(1.5, 0.1),    // [2] iter-2 initial (fresh remeasure): AZ still exceeds gate
            R(0.2, 0.05),   // [3] iter-2 correction (AZ-only; ALT already below threshold): below threshold; AZ iter-start=1.5 > gate → one more pass
            R(0.2, 0.05),   // [4] iter-3 initial → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task Ceiling_OnlyAltExceedsCeiling_RequiresExtraIteration()
    {
        // Iter-1 start: AZ=0.5 ≤ 0.999, ALT=2.0 > 0.999 → gate fails (ALT alone is enough).
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.5, 2.0),    // [0] iter-1 initial: outside gate (ALT alone exceeds it)
            R(0.1, 1.5),    // [1] iter-1 probe result: AZ Δ=0.4→coeff=12500, ALT Δ=0.5→coeff=10000; not converged; breaks
            R(0.1, 1.5),    // [2] iter-2 initial (fresh remeasure): ALT still exceeds gate
            R(0.05, 0.2),   // [3] iter-2 correction (ALT-only; AZ already below threshold): below threshold; ALT iter-start=1.5 > gate → one more pass
            R(0.05, 0.2),   // [4] iter-3 initial → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task Ceiling_BothWithinCeiling_ConvergesImmediately()
    {
        // Iter-1 start within gate on both axes → gate passes → converge in inner loop.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.8, 0.5),   // [0] initial
            R(0.8, 0.5),   // [1] probe pre
            R(0.6, 0.4),   // [2] probe post (AZ Δ=0.2→coeff_az=25000, ALT Δ=0.1→coeff_alt=50000)
            R(0.6, 0.4),   // [3] re-measure — iter-1 start: both ≤ 0.999
            R(0.1, 0.1),   // [4] correction → below threshold; gate passes → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.False(LogContains(log, "one more pass"));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 4. DIRECTION FLIP SCENARIOS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task DirectionFlip_AboveThreshold_StartsNewIteration_ThenConverges()
    {
        // Iter-1 start (AZ=3.0) is outside the gate, so its one probe correction is also
        // where the AZ direction flip happens (L→R) — it lands above threshold, so the
        // iteration breaks via the "outside gate" path, not premature convergence.
        // Iter-2 start is within gate but AZ is still above threshold, so it takes one
        // more (AZ-only, since ALT is already below threshold) correction to converge.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(3.0, 2.0),                    // [0] iter-1 initial: outside gate
            R(0.5, 0.1, azDir: "R"),        // [1] iter-1 probe result: AZ flips (L→R) here; coeff_az/coeff_alt learned;
                                             //     AZ=0.5 still above threshold → not converged; breaks (outside gate)
            R(0.5, 0.1, azDir: "R"),        // [2] iter-2 initial (fresh remeasure): within gate, AZ still above threshold
            R(0.1, 0.1, azDir: "R"),        // [3] iter-2 correction (AZ-only) → converges (within threshold and gate)
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, corrections);   // iter-1 flip probe + iter-2 correction
        Assert.True(LogContains(log, "direction flip"));
        Assert.False(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task DirectionFlip_BelowThreshold_LargeIterStart_RequiresExtraIteration()
    {
        // THE KEY SCENARIO: iter-1 start (AZ=5.0, ALT=3.0) is outside the gate. Its single
        // probe correction both flips direction on each axis AND lands below threshold —
        // The ceiling gate must still reject here (iter-start was large) and fire another
        // iteration, rather than accepting this as real convergence. Iter-2 start is
        // within threshold and gate → converges immediately.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(5.0, 3.0),                               // [0] iter-1 initial: outside gate
            R(0.1, 0.1, azDir: "R", altDir: "DOWN"),   // [1] iter-1 probe result: both axes flip AND land below
                                                        //     threshold; iter-start was large → gate fails → one more pass
            R(0.1, 0.1, azDir: "R", altDir: "DOWN"),   // [2] iter-2 initial → within threshold and gate → converge
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, corrections);   // single probe correction (flip + below threshold happen together)
        Assert.True(LogContains(log, "direction flip"));
        Assert.True(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task DirectionFlip_BelowThreshold_SmallIterStart_ConvergesInFlipHandler()
    {
        // Overshoot lands below threshold AND iter-start is small (within gate).
        // Must converge directly in the inner loop — no extra iteration needed.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.8, 0.5),                               // [0] initial
            R(0.6, 0.3),                               // [1] probe: coeff=25000 each
            R(0.1, 0.1, azDir: "R", altDir: "DOWN"),   // [2] step 2: both flip, below threshold
                                                        //  gate: AZ=0.6 ≤ 0.999, ALT=0.3 ≤ 0.999 → PASS → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "direction flip"));
        Assert.False(LogContains(log, "one more pass"));
    }

    [Fact]
    public async Task DirectionFlip_AzOnly_AltContinues()
    {
        // AZ flips while ALT stays in same direction. Both land below threshold;
        // iter-start is within gate → converges immediately in inner loop.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(0.9, 0.5),                   // [0] initial: both ≤ gate (0.9 ≤ 0.999)
            R(0.8, 0.4),                   // [1] probe: coeff_az=50000, coeff_alt=50000
            R(0.1, 0.3, azDir: "R"),       // [2] step 2: AZ direction flip; AZ=0.1<thresh, ALT=0.3<thresh
            // Both below threshold, iter-start ≤ gate → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "direction flip"));
    }

    [Fact]
    public async Task DirectionFlip_OnSkippedAxis_DoesNotLockIt()
    {
        // REGRESSION (live run 2026-09-07, session_2026-09-07_23-49-13.log #5.1): ALT was below
        // Floor so it was commanded 0 steps, yet its reading crossed zero and the loop logged
        // "ALT direction flip (UP→DOWN), locked for this pass". An axis we never moved cannot
        // have overshot — that is plate-solve noise, and 20 m/s wind that night made it routine.
        // The bogus lock is invisible while the axis stays below Floor (it computes 0 steps
        // either way) and only bites when a later pass puts it back above Floor, as here.
        var (log, loop, serial) = BuildLogged(S(), new[]
        {
            R(5.0, 3.0),                    // [0] iter-1 initial: both > ceiling → aggressive; coeffs null → probe 5000/5000
            R(4.0, 2.0),                    // [1] 1.1 post: both moved 1.0' → coeffs learned; one shot, then fresh iteration
            R(0.9, 0.2),                    // [2] iter-2 initial: both ≤ ceiling → precise, inner loop may repeat.
                                            //     2.1 → AZ 4500st, ALT 0st (0.2' < floor 0.333')
            R(0.5, 0.2, altDir: "DOWN"),    // [3] 2.1 post: ALT crosses zero on the axis we did NOT move.
                                            //     2.2 → AZ only, ALT still below floor
            R(0.4, 0.6, altDir: "DOWN"),    // [4] 2.2 post: ALT back above floor and genuinely needs DOWN.
                                            //     2.3 → AZ + ALT 3000st DOWN  (0st if it was wrongly locked)
            R(0.2, 0.2, altDir: "DOWN"),    // [5] 2.3 post: both below floor, iter-start within ceiling → converged
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.False(LogContains(log, "ALT direction flip"));
        // AltPos 5000 = the iter-1 probe alone, i.e. ALT was locked out and never corrected.
        Assert.True(serial.AltPos < 5000,
            $"ALT was locked by a flip on a pass where it moved 0 steps, so the later " +
            $"above-floor correction never happened (AltPos={serial.AltPos}).");
    }

    [Fact]
    public async Task ConvergedAtGate_PublishesFinalMeasurement_NotJustTheLastCorrection()
    {
        // REGRESSION (reported from the rig 2026-09-08, session_2026-09-08_21-38-03.log): the run
        // converged at 0'21.1" but the dockable kept showing 1'34.4" — the #1.1 in-cycle reading,
        // one measurement stale. A converged run exits through the top-of-iteration gate, so the
        // winning measurement is never followed by an IterationCompleted; a UI driven only by that
        // event is structurally unable to display the final result. MeasurementReceived closes it.
        var (loop, _) = Build(S(), new[]
        {
            R(1.6,  0.1),   // [0] iter-1 initial: AZ > ceiling → aggressive; ALT below floor → 0 steps
            R(1.57, 0.1),   // [1] 1.1 post: barely moved — the reading the panel used to freeze on
            R(0.1,  0.1),   // [2] iter-2 initial: below floor and within ceiling → converged at the gate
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

        // …and that reading is one IterationCompleted never carried: its last after-value is the
        // stale 1.57. Without MeasurementReceived the UI has no path to the converged number.
        Assert.Single(iterations);
        Assert.Equal(1.57, iterations[^1].AzErrorAfter, 3);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5. BELOW-THRESHOLD CORRECTION (one or more inner steps land in tolerance)
    // ══════════════════════════════════════════════════════════════════════════
    //
    // These tests verify the IsConverged+Ceiling gate in the inner loop.

    [Fact]
    public async Task BelowThreshold_SmallIterStart_ConvergesInSingleInnerStep()
    {
        // Probe then one correction brings both axes below threshold; gate passes →
        // converges without a third inner step.
        var (loop, _) = Build(S(), new[]
        {
            R(0.5, 0.4),   // [0] initial
            R(0.4, 0.3),   // [1] probe: coeff=50000 each
            R(0.04, 0.04), // [2] correction → below threshold; gate passes → converge
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, corrections);   // probe step + correction step
    }

    [Fact]
    public async Task BelowThreshold_LargeIterStart_RequiresExtraOuterIteration()
    {
        // Iter-1 start (AZ=2.0, ALT=1.5) is outside the gate. Its single probe correction
        // lands both axes below threshold directly, but iter-start was large → gate fails
        // → one more pass. Iter-2 start is within threshold and gate → converges.
        var (log, loop, _) = BuildLogged(S(), new[]
        {
            R(2.0, 1.5),   // [0] iter-1 initial: outside gate
            R(0.04, 0.04), // [1] iter-1 probe result: lands below threshold directly; iter-start large → gate fails → one more pass
            R(0.04, 0.04), // [2] iter-2 initial → within threshold and gate → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "one more pass"));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 5b. COEFFICIENT PERSISTENCE BETWEEN RUNS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Coefficients_PreservedBetweenRuns_NoProbingOnSecondRun()
    {
        // Re-using the same AlignmentLoop instance without ResetCoefficients() skips
        // the cold-start probe on the second run — coefficients are already known.
        // Use initial within gate (≤0.999) so Run 1 converges within iter 1.
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            // ── Run 1 (probe required) ──
            R(0.9, 0.7),   // [0] initial: within gate (0.9≤0.999, 0.7≤0.999)
            R(0.8, 0.6),   // [1] probe → learns coefficients. BothMoves=1.
            R(0.1, 0.1),   // [2] correction → converged (gate passes). BothMoves=2.
            // ── Run 2 (no probe — coefficients preserved) ──
            R(0.9, 0.5),   // [3] initial: not converged, within gate
            R(0.1, 0.1),   // [4] step 1 (computed steps, not ProbeSteps) → converged. BothMoves=3.
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        var run1 = await RunLoop(loop);
        Assert.Equal(LoopStopReason.Converged, run1.Reason);
        int bothAfterRun1 = serial.BothMoves;   // 2: probe + correction

        var run2 = await RunLoop(loop);
        Assert.Equal(LoopStopReason.Converged, run2.Reason);
        // Run 2 must have added exactly 1 BothMove (correction only, no probe move)
        Assert.Equal(1, serial.BothMoves - bothAfterRun1);
        Assert.Equal(2, serial.HomeAzCalls);   // one HOME AZ per completed run
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 6. SINGLE-AXIS CORRECTION
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task OnlyAzNeedsCorrection_AltBelowNoiseFloor_UsesMoveAzOnly()
    {
        // Iter-1 (outside gate): probe → coeff null → ProbeSteps for both axes → MoveBothAsync.
        // After probe, both coefficients are learned; not converged (AZ still above threshold)
        // → breaks to iter-2. Iter-2 (still outside gate): ALT=0.3 already below threshold
        // → altSteps=0 → MoveAzAsync only.
        var (loop, serial) = Build(S(), new[]
        {
            R(3.0, 1.5),   // [0] iter-1 initial: outside gate
            R(1.5, 0.3),   // [1] iter-1 probe result: azMoved=1.5'→coeff_az=3333; altMoved=1.2'→coeff_alt=4167. BothMoves=1. Breaks (outside gate).
            R(1.5, 0.3),   // [2] iter-2 initial (fresh remeasure): still outside gate
            R(0.1, 0.25),  // [3] iter-2 correction (AZ-only, ALT already <threshold): below threshold; gate fails (iter-start AZ=1.5>0.999) → one more pass
            R(0.1, 0.25),  // [4] iter-3 initial → outer gate converges
        });

        await RunLoop(loop);

        Assert.Equal(1, serial.AzOnlyMoves);
        Assert.Equal(0, serial.AltOnlyMoves);
        Assert.Equal(1, serial.BothMoves);   // probe step
    }

    [Fact]
    public async Task OnlyAltNeedsCorrection_AzBelowNoiseFloor_UsesMoveAltOnly()
    {
        // Iter-1 (outside gate): probe → coeff null → ProbeSteps for both axes → MoveBothAsync.
        // After probe, both coefficients are learned; not converged (ALT still above threshold)
        // → breaks to iter-2. Iter-2 (still outside gate): AZ=0.2 already below threshold
        // → azSteps=0 → MoveAltAsync only.
        var (loop, serial) = Build(S(), new[]
        {
            R(1.5, 3.0),   // [0] iter-1 initial: outside gate
            R(0.2, 1.5),   // [1] iter-1 probe result: azMoved=1.3'→coeff_az=3846; altMoved=1.5'→coeff_alt=3333. BothMoves=1. Breaks (outside gate).
            R(0.2, 1.5),   // [2] iter-2 initial (fresh remeasure): still outside gate
            R(0.15, 0.1),  // [3] iter-2 correction (ALT-only, AZ already <threshold): below threshold; gate fails (iter-start ALT=1.5>0.999) → one more pass
            R(0.15, 0.1),  // [4] iter-3 initial → outer gate converges
        });

        await RunLoop(loop);

        Assert.Equal(0, serial.AzOnlyMoves);
        Assert.Equal(1, serial.AltOnlyMoves);
        Assert.Equal(1, serial.BothMoves);   // probe step
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 7. INNER-LOOP MECHANICS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task BothAxes_MovedSimultaneously_WhenBothNeedCorrection()
    {
        // When both axes need correction, MoveBothAsync must be used for each step.
        // Iter-1 start is outside the gate; its probe moves both axes but the resulting
        // deltas stay below the coefficient-learning floor, so coefficients stay null and
        // it's not converged → breaks to iter-2. Iter-2 start is within gate; its first
        // step still uses ProbeSteps (coefficients still null) → both axes move again,
        // then converges.
        var (loop, serial) = Build(S(), new[]
        {
            R(1.0, 0.5),   // [0] iter-1 initial: outside gate (1.0>0.999) → probe both axes
            R(0.9, 0.4),   // [1] iter-1 probe result: deltas <threshold on both → coeffs stay null; not converged; breaks
            R(0.9, 0.4),   // [2] iter-2 initial (fresh remeasure): within gate (0.9≤0.999)
            R(0.1, 0.1),   // [3] iter-2 correction: coeffs still null → probe both axes again → converges
        });

        await RunLoop(loop);

        Assert.Equal(2, serial.BothMoves);   // iter-1 probe + iter-2 probe
        Assert.Equal(0, serial.AzOnlyMoves);
        Assert.Equal(0, serial.AltOnlyMoves);
    }

    [Fact]
    public async Task MultipleInnerCorrections_AllWithinOneOuterIteration()
    {
        // Probe + three corrections all within outer iter 1 — iter-start within gate (0.9≤0.999).
        var (loop, _) = Build(S(), new[]
        {
            R(0.9, 0.8),   // [0] initial: both ≤ gate=0.999
            R(0.8, 0.6),   // [1] probe: learns coefficients
            R(0.5, 0.4),   // [2] correction 1 — above threshold
            R(0.35, 0.34), // [3] correction 2 — still above (0.35>0.333, 0.34>0.333)
            R(0.1,  0.1),  // [4] correction 3 — below threshold, gate passes → converge
        });

        int corrections = 0;
        loop.IterationCompleted += _ => corrections++;

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(4, corrections);   // probe + 3 corrections
        Assert.Equal(1, result.Iterations);
    }

    [Fact]
    public async Task MaxCorrectionsPerIteration_Exceeded_StartsNextOuterIteration()
    {
        // MaxCorrectionsPerIteration=2; inner needs 3 — outer iter 1 caps at 2,
        // outer iter 2 finishes with 1 more correction.
        var (log, loop, _) = BuildLogged(S(maxCorrectionsPerIter: 2), new[]
        {
            R(1.0, 0.8),   // [0] initial
            R(1.0, 0.8),   // [1] probe pre
            R(0.8, 0.6),   // [2] probe post (coeff=25000)
            R(0.8, 0.6),   // [3] re-measure
            R(0.5,  0.4),  // [4] 1.1 — above threshold
            R(0.35, 0.34), // [5] 1.2 — above threshold; cap reached → break to iter 2
            R(0.1,  0.1),  // [6] 2.1 — below threshold, gate passes → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.True(LogContains(log, "MaxCorrectionsPerIteration"));
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 8. MAX ITERATIONS
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task MaxIterations_Reached_ReturnsMaxIterationsReason()
    {
        // Error stays above threshold throughout — hits the iteration cap.
        var (loop, _) = Build(S(maxIterations: 2, maxCorrectionsPerIter: 1), new[]
        {
            R(2.0, 1.0),   // [0] initial
            R(2.0, 1.0),   // [1] probe pre
            R(1.5, 0.8),   // [2] probe post
            R(1.5, 0.8),   // [3] re-measure
            R(0.5, 0.4),   // [4] iter-1 correction — above threshold
            R(0.4, 0.35),  // [5] iter-2 correction — still above threshold
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.MaxIterations, result.Reason);
        Assert.Equal(2, result.Iterations);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 9. HOME SCREWS (HomeScrewsAsync)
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
            R(2.0, 1.0),
            R(2.0, 1.0),
            R(1.5, 0.8),
            R(1.5, 0.8),
            R(0.5, 0.4),
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.MaxIterations, result.Reason);
        Assert.Equal(1, serial.HomeAzCalls);
    }

    [Fact]
    public async Task HomeScrews_NotCalledAfterError()
    {
        // Probe failure → Error exit → HomeAzAsync must NOT be called.
        var (loop, serial) = Build(S(), new[]
        {
            R(5.0, 2.0),   // initial — coeffs null, queue exhausts on second correction → error
            R(5.0, 2.0),
            R(5.0, 2.0),
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Equal(0, serial.HomeAzCalls);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 10. ALT BACKLASH DETECTION
    // ══════════════════════════════════════════════════════════════════════════

    // Moved to AltBacklashTests (2026-09-10). The test that lived here encoded the old learner —
    // one averaged deficit per reversal — which item 3 replaced with totals summed per episode.

    // ══════════════════════════════════════════════════════════════════════════
    // 10b. COEFFICIENT OUTLIER HANDLING (median + clamp, 2026-08-31)
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Coeff_ActiveValueIsMedian_NotMean()
    {
        // Buffer [1000, 1000, 1000, 9000]: median 1000, mean 3000. Both axes start
        // within Ceiling → precise branch at 100% × Damper(100), so the commanded steps
        // read the active coefficient straight back out:
        //   median → 0.6' × 1000 = 600 steps      mean → 0.6' × 3000 = 1800 steps
        var settings = S(ceilingArcmin: 0.999, damperPercent: 100);
        settings.Calibration.CoeffSamplesAz.AddRange(new[] { 1000.0, 1000.0, 1000.0, 9000.0 });
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(0.6, 0.6),   // [0] iter-1 initial: both precise
            R(0.1, 0.1),   // [1] correction lands below floor → converges
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(600, serial.AzPos);
    }

    [Fact]
    public async Task Coeff_ImplausibleSample_IsRejectedAndBufferUnchanged()
    {
        // The real failure shape: a large commanded move followed by a barely-moved
        // measurement (plate-solve noise on the "before" reading) yields a wildly
        // inflated sample. 10000 steps ÷ 0.5' moved = 20000 st/', 20x the current 1000.
        var settings = S(ceilingArcmin: 0.999, aggressivenessPercent: 50, damperPercent: 100);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (log, loop, _) = BuildLogged(settings, new[]
        {
            R(20.0, 0.1),   // [0] iter-1 initial: AZ aggressive (ALT below floor → no ALT move)
            R(19.5, 0.1),   // [1] 10000 steps moved only 0.5' → c = 20000 → rejected
            R(0.1,  0.1),   // [2] iter-2 initial → converges
        });

        await RunLoop(loop);

        Assert.Contains(log, m => m.Contains("rejected as an outlier"));
        Assert.Single(settings.Calibration.CoeffSamplesAz);            // buffer never grew
        Assert.Equal(1000, settings.Calibration.CoeffSamplesAz[0]);
    }

    [Fact]
    public async Task Coeff_ThreeConsecutiveRejections_ForcesAcceptance()
    {
        // Lock-out escape: if the mechanism genuinely changes, every new sample looks
        // like an outlier. Three rejections in a row and the next one is taken.
        var settings = S(ceilingArcmin: 0.999, aggressivenessPercent: 50, damperPercent: 100);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (log, loop, _) = BuildLogged(settings, new[]
        {
            R(20.0, 0.1),   // [0] iter-1 initial
            R(19.5, 0.1),   // [1] c = 10000/0.5 = 20000 → reject #1
            R(19.5, 0.1),   // [2] iter-2 initial
            R(19.0, 0.1),   // [3] c =  9750/0.5 = 19500 → reject #2
            R(19.0, 0.1),   // [4] iter-3 initial
            R(18.5, 0.1),   // [5] c =  9500/0.5 = 19000 → third in a row → accepted
            R(0.1,  0.1),   // [6] iter-4 initial → converges
        });

        await RunLoop(loop);

        Assert.Contains(log, m => m.Contains("rejections in a row"));
        Assert.Equal(2, settings.Calibration.CoeffSamplesAz.Count);
        Assert.Equal(19000, settings.Calibration.CoeffSamplesAz[1], 0);
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 11. COEFFICIENT PERSISTENCE
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Coefficients_Reset_ForcesReprobeOnNextRun()
    {
        // ResetCoefficients() clears learned values → next RunAsync must probe again.
        // Use initial within gate so each run converges within iter 1.
        var serial = new FakeApaSerial();
        var tppa   = new SequentialTppaClient(new[]
        {
            // ── Run 1 (probe required) ──
            R(0.8, 0.6),   // initial: within gate
            R(0.7, 0.5),   // probe → learns coeff. BothMoves=1.
            R(0.1, 0.1),   // correction → converged. BothMoves=2.
            // ── Run 2 (after reset — must probe again) ──
            R(0.8, 0.6),   // initial
            R(0.7, 0.5),   // probe again (coeff reset). BothMoves=3.
            R(0.1, 0.1),   // correction → converged. BothMoves=4.
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        await RunLoop(loop);
        int bothAfterRun1 = serial.BothMoves;  // 2: probe + correction

        loop.ResetAll();
        await RunLoop(loop);
        int bothInRun2 = serial.BothMoves - bothAfterRun1;  // must be 2: probe + correction again
        Assert.Equal(2, bothInRun2);
    }

    [Fact]
    public async Task Probe_LearnedCoefficientMatchesExpectedArithmetic()
    {
        // Probe: before=R(3.0,2.0), after=R(1.5,0.8), probeSteps=5000
        //   azMoved=1.5' → coeff_az = 5000/1.5 = 3333
        //   altMoved=1.2' → coeff_alt = 5000/1.2 = 4167
        // Iter-1 start is outside the gate, so it takes exactly one probe step (this
        // single before/after pair) then breaks to a fresh iteration — the coefficients
        // learned from that one probe are what's asserted below.
        var (loop, _) = Build(S(), new[]
        {
            R(3.0, 2.0),   // [0] iter-1 initial: outside gate
            R(1.5, 0.8),   // [1] iter-1 probe result: azMoved=1.5' → coeff_az=3333; altMoved=1.2' → coeff_alt=4167; breaks (outside gate)
            R(0.1, 0.1),   // [2] iter-2 initial → within threshold and gate → converge
        });

        double? coeffAz = null, coeffAlt = null;
        loop.IterationCompleted += r =>
        {
            if (r.CoeffAz  is not null) coeffAz  = r.CoeffAz;
            if (r.CoeffAlt is not null) coeffAlt = r.CoeffAlt;
        };

        await RunLoop(loop);

        Assert.NotNull(coeffAz);
        Assert.InRange(coeffAz!.Value,  2_500, 4_000);   // probe → 3333

        Assert.NotNull(coeffAlt);
        Assert.InRange(coeffAlt!.Value, 3_500, 5_000);   // probe → 4167
    }

    // ══════════════════════════════════════════════════════════════════════════
    // 12. FLOOR/CEILING REFACTOR — per-axis branch selection + Damper
    // ══════════════════════════════════════════════════════════════════════════
    //
    // These seed Calibration.CoeffSamplesAz/Alt directly (constructor reads them) instead of running
    // a probe, so the resulting step counts are deterministic and can be asserted exactly.

    [Fact]
    public async Task MixedAxis_CeilingSelectsPerAxisBranch_AggressiveAxisGetsScaledTarget()
    {
        // AZ starts above Ceiling (2.0 > 0.999) → aggressive branch: target% = Aggressiveness(50) × Damper(60) / 100 = 30%.
        //   steps = 2.0' × coeff(1000) × 30% = 600
        // ALT starts at/below Ceiling (0.5 ≤ 0.999) → precise branch: target% = 100 × Damper(60) / 100 = 60%.
        //   steps = 0.5' × coeff(1000) × 60% = 300
        // Because AZ is aggressive, the whole iteration takes exactly this one correction
        // (for both axes, even the precise one) then tears down for a fresh iteration —
        // iter-2's initial reading is already converged, ending the run.
        var settings = S(ceilingArcmin: 0.999, aggressivenessPercent: 50, damperPercent: 60);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(2.0, 0.5),   // [0] iter-1 initial: AZ aggressive, ALT precise (mixed)
            R(1.0, 0.2),   // [1] iter-1 single correction result: not converged → breaks to fresh iteration
            R(0.1, 0.1),   // [2] iter-2 initial → within floor and ceiling → converge
        });

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.BothMoves);
        Assert.Equal(600, serial.AzPos);    // AZ "L" → +steps
        // R(...) altDir defaults to "UP", but SequentialTppaClient round-trips it through a
        // signed raw value and TppaResult.From() re-derives AltDirection using the real
        // (inverted) TPPA convention — so this comes back as "DOWN" and moves AltPos negative.
        Assert.Equal(-300, serial.AltPos);
    }

    [Fact]
    public async Task DamperPercent_ScalesStepsInPreciseBranch()
    {
        // Both axes start at/below Ceiling (0.6 ≤ 0.999) → precise branch, target% = 100.
        // Damper=50 still scales the resulting steps: 0.6' × coeff(1000) × 50% = 300 per axis.
        var settings = S(ceilingArcmin: 0.999, damperPercent: 50);
        settings.Calibration.CoeffSamplesAz.Add(1000);
        settings.Calibration.CoeffSamplesAlt.Add(1000);

        var (loop, serial) = Build(settings, new[]
        {
            R(0.6, 0.6),   // [0] initial: both within ceiling → precise branch
            R(0.1, 0.1),   // [1] correction result → converges (within floor and ceiling)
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

    // ══════════════════════════════════════════════════════════════════════════
    // 13. CANCELLATION & MOTOR ERROR
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Cancelled_DuringInnerLoop_PropagatesAndDoesNotHome()
    {
        // Simulates a user clicking Stop mid-correction: the token is cancelled the instant
        // the probe move fires, so the very next MeasureAsync (SequentialTppaClient's
        // ct.ThrowIfCancellationRequested() before dequeuing the next item) throws.
        // AlignmentLoop's catch clauses explicitly exclude OperationCanceledException, so it
        // propagates all the way out of RunAsync uninterrupted — no LoopCompleted event fires,
        // and neither HomeScrewsAsync call site is ever reached.
        using var cts = new CancellationTokenSource();
        var serial = new FakeApaSerial { CancelOnMove = cts };
        var tppa = new SequentialTppaClient(new[]
        {
            R(5.0, 3.0),   // [0] iter-1 initial: outside ceiling → probe correction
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
        // Arduino throws (e.g. driver fault, serial disconnect) on the probe move itself —
        // caught by AlignmentLoop's move try/catch → Error exit, HOME AZ must NOT be called.
        var serial = new FakeApaSerial { ThrowOnMove = new InvalidOperationException("driver fault") };
        var tppa   = new SequentialTppaClient(new[]
        {
            R(5.0, 3.0),   // [0] iter-1 initial: outside ceiling → attempts probe correction, throws on move
        });
        var loop = new AlignmentLoop(serial, tppa, S());

        var result = await RunLoop(loop);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("Motor error", result.ErrorMessage);
        Assert.Equal(0, serial.HomeAzCalls);
    }
}
