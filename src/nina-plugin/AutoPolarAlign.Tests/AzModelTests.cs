using System.Text.Json;
using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// AZ is affine — steps = take-up + slope × arcmin (2026-09-28). Every move loses ~600 steps past
/// the contact sensor before the mount moves, so a steps/arcmin ratio learned from small moves
/// over-corrects large ones ~2.7×.
/// </summary>
[Collection("SettingsFile")]
public class AzModelTests
{
    // Exact samples on steps = takeUp + slope × moved, over a spread of move sizes.
    private static List<AzMoveSample> Line(double takeUp, double slope, params double[] moved)
        => moved.Select(m => new AzMoveSample((long)Math.Round(takeUp + slope * m), m)).ToList();

    [Fact]
    public void FitAffine_RecoversTakeUpAndSlope_FromNoisyMoves()
    {
        // The measured shape: ~600 st take-up, ~600 st/', moves from 0.5' to 60', with ±0.1'
        // of read noise on each movement.
        var rnd     = new Random(7);
        var samples = new[] { 0.5, 0.8, 1.2, 2.0, 3.1, 4.4, 6.0, 9.0, 15.0, 25.0, 40.0, 60.0 }
            .Select(m => new AzMoveSample((long)Math.Round(600 + 600 * m), m + (rnd.NextDouble() - 0.5) * 0.2))
            .ToList();

        var fit = AzMotionModel.FitAffine(samples);

        Assert.NotNull(fit);
        Assert.InRange(fit!.TakeUpSteps,    500, 700);
        Assert.InRange(fit.StepsPerArcmin,  590, 610);
    }

    [Fact]
    public void Compact_ShowsTakeUpAndSlope_OrSlopeAloneWithoutTakeUp()
    {
        Assert.Equal("681 + 596.7 st/'", new AzMotionModel(680.6, 596.71, "affine n=30").Compact());
        Assert.Equal("1398.0 st/'", new AzMotionModel(0, 1398, "ratio").Compact());
    }

    [Fact]
    public void FitAffine_OneWildSample_BarelyMovesIt()
    {
        var samples = Line(600, 600, 0.5, 1.0, 2.0, 3.0, 5.0, 8.0, 12.0, 20.0, 30.0);
        samples.Add(new AzMoveSample(900, 4.0));   // a stale read: 900 st "moved" 4'

        var fit = AzMotionModel.FitAffine(samples)!;

        Assert.InRange(fit.TakeUpSteps,   550, 650);
        Assert.InRange(fit.StepsPerArcmin, 580, 620);
    }

    [Fact]
    public void Fit_WithoutSpreadInMovement_FallsBackToTheRatio()
    {
        // Five moves of the same size cannot pin a slope down: no affine fit, and Fit() falls back
        // to the ratio median over moves above the floor.
        var samples = Enumerable.Repeat(new AzMoveSample(1800, 2.0), 5).ToList();

        Assert.Null(AzMotionModel.FitAffine(samples));
        var fit = AzMotionModel.Fit(samples, floorArcmin: 0.4)!;
        Assert.Equal(0, fit.TakeUpSteps);
        Assert.Equal(900, fit.StepsPerArcmin, 3);
    }

    [Fact]
    public void Model_ExpectsNoMovementUntilTheTakeUpIsSpent()
    {
        var m = new AzMotionModel(600, 600, "test");

        Assert.Equal(0,    m.ExpectedMove(400));
        Assert.Equal(1.0,  m.ExpectedMove(1200), 6);
        Assert.Equal(1200, m.StepsFor(1.0));
    }

    [Fact]
    public void AzMoves_RoundTripThroughCalibrationJson()
    {
        var cal = new CalibrationStore();
        cal.AzMoves.AddRange(Line(600, 600, 1.0, 2.5));

        var back = JsonSerializer.Deserialize<CalibrationStore>(JsonSerializer.Serialize(cal))!;

        Assert.Equal(cal.AzMoves, back.AzMoves);
        Assert.False(back.IsEmpty);
    }

    // ── In the loop ───────────────────────────────────────────────────────────

    // Levels 20" 60" 600" → bands: < 0.333' converged, < 1', < 10', above. ALT sits at 0.1' and is
    // converged throughout, so every correction is AZ-only.
    private static PluginSettings S(int aggressiveness, IEnumerable<AzMoveSample> azMoves)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 5,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60, 600 },
            AggressivenessPercent      = aggressiveness,
            PostMoveResultsToSkip      = 0,
            PostMoveSettleReads        = 0,
        };
        s.Calibration.AzMoves.AddRange(azMoves);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        return s;
    }

    private static TppaResult R(double az, string azDir = "L") => new()
    {
        AzimuthError = az, AltitudeError = 0.1, TotalError = Math.Sqrt(az * az + 0.01),
        AzDirection  = azDir, AltDirection = "UP",
    };

    private static Task<(FakeApaSerial serial, List<string> log, LoopCompletedArgs result)>
        Run(PluginSettings settings, params TppaResult[] script)
        => Run(new FakeApaSerial(), settings, script);

    private static async Task<(FakeApaSerial serial, List<string> log, LoopCompletedArgs result)>
        Run(FakeApaSerial serial, PluginSettings settings, params TppaResult[] script)
    {
        var loop   = new AlignmentLoop(serial, new SequentialTppaClient(script), settings);
        var log    = new List<string>();
        loop.StatusChanged += log.Add;
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return (serial, log, completed!);
    }

    private static readonly double[] Spread = { 0.5, 1.0, 2.0, 3.0, 5.0, 8.0, 12.0, 20.0, 30.0, 45.0 };

    [Fact]
    public async Task Steps_AreTakeUpPlusSlopeTimesTheAggressiveShareOfTheError()
    {
        // Take-up 500, slope 1000, 50 %: AZ 2.0' → 500 + 1000 × 1.0' = 1500 steps. The old ratio
        // model can only scale the whole thing: 2.0' × ratio × 50 %.
        var settings = S(50, Line(500, 1000, Spread));

        var (serial, _, result) = await Run(settings,
            R(2.0),    // [0] initial: band 3 → target 1.0'
            R(0.5),    // [1] 1.1 — crossed 1.0' → iteration 2
            R(0.1));   // [2] fresh read → converged at the gate

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal("AZ L 1500", serial.MoveLog[0]);
    }

    [Fact]
    public async Task FirstLargeMove_IsNotOvershotTheWayTheInflatedRatioDid()
    {
        // 2026-09-25: AZ 65' with a ratio median of 1647 commanded 57,584 steps at 50 % and moved
        // 93' — changing sign. The fitted model (take-up 600, 600 st/') asks for 600 + 600 × 32.5'.
        var settings = S(50, Line(600, 600, Spread));

        var (serial, _, _) = await Run(settings,
            R(65.0),   // [0] initial: band 4 → target 10'
            R(32.0),   // [1] 1.1 — still band 4, correct again
            R(9.0),    // [2] 1.2 — crossed 10' → iteration 2
            R(0.1));   // [3] fresh read → converged at the gate

        Assert.Equal($"AZ L {600 + 600 * 32.5:F0}", serial.MoveLog[0]);
    }

    [Fact]
    public async Task ReversalAndItsPlay_AreNotLearned_UntilAzResponds()
    {
        // Take-up 500, slope 1000, 100 %.
        //   1.1  L 2500 (500 + 1000 × 2.0) → lands 0.5' R: learned; AZ changed sign → iteration 2.
        //   2.1  R 1300 — the fake's push screw must reach the rod (last move was L): a reversal,
        //        not learned. AZ moves only 0.05'.
        //   2.2  R 1250 — expected (1250 − 500)/1000 = 0.75', moved 0.05': still in play.
        //   2.3  R 1200 — moved 0.5' ≥ half of 0.70': AZ responded — also not learned. 0.2' converges.
        var settings = S(100, Line(500, 1000, Spread));
        int seeded   = settings.Calibration.AzMoves.Count;

        var (serial, log, result) = await Run(settings,
            R(2.0),                // [0] initial: band 3
            R(0.5,  "R"),          // [1] 1.1 — sign change
            R(0.8,  "R"),          // [2] iter-2 initial: band 2 → target 0.333'
            R(0.75, "R"),          // [3] 2.1
            R(0.7,  "R"),          // [4] 2.2
            R(0.2,  "R"));         // [5] 2.3 → converged

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(new[] { "AZ L 2500", "AZ R 1300", "AZ R 1250", "AZ R 1200" }, serial.MoveLog);
        Assert.Equal(seeded + 1, settings.Calibration.AzMoves.Count);   // only the L move
        Assert.Contains(log, s => s.StartsWith("AZ reversal:", StringComparison.Ordinal));
        Assert.Contains(log, s => s.Contains("still taking up play"));
        Assert.Contains(log, s => s.Contains("AZ responded, play taken up"));
    }

    [Fact]
    public async Task DirectionChange_IsAReversal_EvenWhenThePushScrewReportsTouching()
    {
        // 2026-10-07 19:53: iteration 4 pushed R, iteration 5 pushed L with pushTouch=1,retractTouch=1
        // (both screws on the rod). The loop trusted pushTouch, learned four dead-travel moves
        // (6737 st, 0.13' in all) and the fit drifted 653 + 596 → 835 + 641 st/'.
        // Same script as ReversalAndItsPlay_AreNotLearned_UntilAzResponds, but the firmware never
        // reports a reversal — the change of direction alone must catch it.
        var settings = S(100, Line(500, 1000, Spread));
        int seeded   = settings.Calibration.AzMoves.Count;

        var (serial, log, result) = await Run(new FakeApaSerial { BothScrewsOnRod = true }, settings,
            R(2.0),                // [0] initial: band 3
            R(0.5,  "R"),          // [1] 1.1 L — sign change
            R(0.8,  "R"),          // [2] iter-2 initial
            R(0.75, "R"),          // [3] 2.1 R — reversal by direction
            R(0.7,  "R"),          // [4] 2.2 R — still in play
            R(0.2,  "R"));         // [5] 2.3 R — responded → converged

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(new[] { "AZ L 2500", "AZ R 1300", "AZ R 1250", "AZ R 1200" }, serial.MoveLog);
        Assert.DoesNotContain(log, s => s.Contains("the push screw had to reach the rod"));
        Assert.Equal(seeded + 1, settings.Calibration.AzMoves.Count);   // only the L move
        Assert.Contains(log, s => s.StartsWith("AZ reversal: L→R", StringComparison.Ordinal));
        Assert.Contains(log, s => s.Contains("still taking up play"));
    }

    [Fact]
    public async Task FirstMoveOfARun_AgainstThePreviousRunsLastPush_IsAReversal()
    {
        // 2026-10-15: the 10-13 run ended pushing L and homed; the next run's first three R pushes
        // reported pushTouch=1 (HOME left both screws on the rod), moved 0.20×/0.40×/0.41× of the
        // model and were all learned. Two runs, each on a fresh loop the way the VM builds them:
        // R, then L — the L run's first push is a reversal and is not learned.
        var settings = S(100, Line(500, 1000, Spread));
        var serial   = new FakeApaSerial { BothScrewsOnRod = true };
        int seeded   = settings.Calibration.AzMoves.Count;

        await Run(serial, settings, R(2.0, "R"), R(0.2, "R"), R(0.1, "R"));
        Assert.Equal("R", settings.Calibration.LastAzDir);
        var (_, log, _) = await Run(serial, settings, R(2.0), R(0.2), R(0.1));

        Assert.Equal(seeded + 1, settings.Calibration.AzMoves.Count);   // only the first run's R
        Assert.Contains(log, s => s.StartsWith("AZ reversal: R→L", StringComparison.Ordinal)
                               && s.Contains("R was the last push before this run"));
        Assert.Equal("L", settings.Calibration.LastAzDir);
    }

    [Fact]
    public async Task FirstMoveOfARun_InThePreviousRunsDirection_IsLearned()
    {
        var settings = S(100, Line(500, 1000, Spread));
        var serial   = new FakeApaSerial { BothScrewsOnRod = true };
        int seeded   = settings.Calibration.AzMoves.Count;

        await Run(serial, settings, R(2.0), R(0.2), R(0.1));
        var (_, log, _) = await Run(serial, settings, R(2.0), R(0.2), R(0.1));

        Assert.Equal(seeded + 2, settings.Calibration.AzMoves.Count);
        Assert.DoesNotContain(log, s => s.StartsWith("AZ reversal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FirstMoveOfARun_WithNoRecordedDirection_IsJudgedByPushTouchAlone()
    {
        // A calibration.json from before LastAzDir existed: nothing to compare with, learn as before.
        var settings = S(100, Line(500, 1000, Spread));
        int seeded   = settings.Calibration.AzMoves.Count;
        Assert.Null(settings.Calibration.LastAzDir);

        var (_, log, _) = await Run(new FakeApaSerial { BothScrewsOnRod = true }, settings, R(2.0), R(0.2), R(0.1));

        Assert.Equal(seeded + 1, settings.Calibration.AzMoves.Count);
        Assert.DoesNotContain(log, s => s.StartsWith("AZ reversal", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyAzMoves_UsesTheLegacyRatio_UntilEnoughMovesAreLogged()
    {
        // Deployed with only the old ratio buffer: behaves as before (2.0' × 800 × 50 % = 800).
        var settings = S(50, Array.Empty<AzMoveSample>());
        settings.Calibration.CoeffSamplesAz.Add(800);

        var (serial, _, _) = await Run(settings, R(2.0), R(0.5), R(0.1));

        Assert.Equal("AZ L 800", serial.MoveLog[0]);
        Assert.Single(settings.Calibration.AzMoves);        // the move was learned as a pair
        Assert.Single(settings.Calibration.CoeffSamplesAz); // and the legacy ratio left alone
    }

    // ── Carried take-up (2026-10-13) ──────────────────────────────────────────

    // The model the loop refits to after learning one more move — what the next push is planned with.
    private static AzMotionModel Refit(double takeUp, double slope, long steps, double moved)
        => AzMotionModel.FitAffine(Line(takeUp, slope, Spread).Append(new AzMoveSample(steps, moved)).ToList())!;

    [Fact]
    public async Task LongPush_TheNextPushIsPlannedWithTheTakeUpItActuallyNeeded()
    {
        // 2026-10-13 #2.1 → #2.2: 3585 st moved 6.24' (model 4.58'), the next push got the full
        // take-up again, ran 2.3× long and changed sign. Here: take-up 500, slope 1000, 50 %.
        //   1.1  8.0' → aim 4.0' → 4500 st, moves 5.5': needed 4500 − 1000 × 5.5 = −1000 take-up.
        //   1.2  2.5' → aim 1.25' → −1000 + slope × 1.25 ≈ 250 st, not 500 + 1250 = 1750.
        var settings = S(50, Line(500, 1000, Spread));
        long expected = (long)Math.Round(-1000 + Refit(500, 1000, 4500, 5.5).StepsPerArcmin * 1.25);

        var (serial, log, result) = await Run(settings,
            R(8.0),    // [0] initial: band 3 → target 1.0'
            R(2.5),    // [1] 1.1 — 5.5' for 4500 st
            R(0.8),    // [2] 1.2 — crossed 1.0' → iteration 2
            R(0.1));   // [3] fresh read → converged at the gate

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal("AZ L 4500", serial.MoveLog[0]);
        Assert.Equal($"AZ L {expected}", serial.MoveLog[1]);
        Assert.InRange(expected, 200, 300);
        Assert.Contains(log, s => s.StartsWith("AZ take-up 500 → -1000st", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ShortPush_TheNextPushKeepsTheModelTakeUp()
    {
        // Reduce-only: 1.1 moves 3.0' for 4500 st (needed 1500 take-up), the next push still uses
        // the model's — a short push never makes the next one bigger.
        var settings = S(50, Line(500, 1000, Spread));
        var refit    = Refit(500, 1000, 4500, 3.0);

        var (serial, log, _) = await Run(settings, R(8.0), R(5.0), R(0.8), R(0.1));

        Assert.Equal($"AZ L {refit.StepsFor(2.5)}", serial.MoveLog[1]);
        Assert.DoesNotContain(log, s => s.StartsWith("AZ take-up", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CarriedTakeUp_DoesNotCrossIntoTheNextIteration()
    {
        // 1.1 runs long (7.2' for 4500 st) and crosses 1.0' → iteration 2. The restart's TPPA slews
        // release the stored motion, so 2.1 is planned from the model again.
        var settings = S(50, Line(500, 1000, Spread));
        var refit    = Refit(500, 1000, 4500, 7.2);

        var (serial, log, _) = await Run(settings,
            R(8.0),    // [0] initial
            R(0.8),    // [1] 1.1 — long, crossed 1.0' → iteration 2
            R(0.9),    // [2] iter-2 initial: band 2 → target 0.333'
            R(0.1));   // [3] 2.1 → converged

        Assert.Equal($"AZ L {refit.StepsFor(0.45)}", serial.MoveLog[1]);
        Assert.DoesNotContain(log, s => s.StartsWith("AZ take-up", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CarriedPush_IsNotLearned_ButStillCarriesIntoTheNextPush()
    {
        // 2026-10-17 #2.2 → #2.3: carried pushes (396 st moved 1.35', 453 st moved 1.51') were
        // learned and pulled the take-up to 0. Take-up 500, slope 1000, 50 %:
        //   1.1  8.0' → 4500 st, moves 5.5': learned, carry −1000.
        //   1.2  2.5' → carried, moves 0.5': NOT learned, carry s2 − k × 0.5.
        //   1.3  2.0' → aim 1.0', planned from 1.2's carry; crosses 1.0' → iteration 2.
        var settings = S(50, Line(500, 1000, Spread));
        int seeded   = settings.Calibration.AzMoves.Count;
        double k     = Refit(500, 1000, 4500, 5.5).StepsPerArcmin;
        long s2      = (long)Math.Round(-1000 + k * 1.25);
        long s3      = Math.Max(100, (long)Math.Round(s2 - k * 0.5 + k * 1.0));

        var (serial, log, result) = await Run(settings,
            R(8.0),    // [0] initial: band 3 → target 1.0'
            R(2.5),    // [1] 1.1
            R(2.0),    // [2] 1.2 — carried, 0.5'
            R(0.8),    // [3] 1.3 — carried, crossed 1.0' → iteration 2
            R(0.1));   // [4] fresh read → converged at the gate

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(new[] { "AZ L 4500", $"AZ L {s2}", $"AZ L {s3}" }, serial.MoveLog);
        Assert.Equal(seeded + 1, settings.Calibration.AzMoves.Count);   // 1.1 only
        Assert.Equal(2, log.Count(s => s.StartsWith("AZ carried push:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task PushStartingWithTheRetractScrewOnTheRod_IsNeitherLearnedNorCarried()
    {
        // 2026-10-17 #5.10/#5.11: CLEAR 37/44 — the rod had crept back onto the retract screw —
        // ran ~0.5× and were learned. Same script as LongPush_…: 1.1 runs long, but with the retract
        // screw touching it is no sample, so 1.2 is planned from the model: 500 + 1000 × 1.25.
        var settings = S(50, Line(500, 1000, Spread));
        int seeded   = settings.Calibration.AzMoves.Count;
        var serial   = new FakeApaSerial { LastAzTrace = new AzMoveTrace(44, 1, null, null, null, null) };

        var (_, log, _) = await Run(serial, settings, R(8.0), R(2.5), R(0.8), R(0.1));

        Assert.Equal(new[] { "AZ L 4500", "AZ L 1750" }, serial.MoveLog);
        Assert.Equal(seeded, settings.Calibration.AzMoves.Count);
        Assert.Contains(log, s => s.StartsWith("AZ: the retract screw was on the rod (44st", StringComparison.Ordinal));
        Assert.DoesNotContain(log, s => s.StartsWith("AZ take-up", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CarriedTakeUp_PlanAtOrBelowZero_StillPushesTheMinimum()
    {
        // 1.1 moves 6.5' for 4500 st → take-up −2000; 1.2 aims 0.75' → −2000 + ~750 < 0.
        var settings = S(50, Line(500, 1000, Spread));

        var (serial, _, _) = await Run(settings, R(8.0), R(1.5), R(0.8), R(0.1));

        Assert.Equal("AZ L 100", serial.MoveLog[1]);
    }
}
