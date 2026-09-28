using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// ALT backlash (item 3): the firmware (1.1) remembers its last ALT direction and reports it with
/// GET BACKLASH; each reversal yields one sample of TOTAL dead travel = firmware compensation +
/// residual, summed over the moves it takes ALT to respond.
/// </summary>
[Collection("SettingsFile")]
public class AltBacklashTests
{
    // ALT-only corrections: AZ 0.1' is in band 1 and converged from the start. Levels 20" 60",
    // coefficients pre-seeded at 1000 st/' and aggressiveness 100, so steps = ALT error × 1000.
    // Signed API convention: AltitudeError > 0 needs DOWN.
    private static PluginSettings S(params double[] legacyBacklash)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 3,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60 },
            AggressivenessPercent      = 100,
            PostMoveResultsToSkip      = 0,
        };
        s.Calibration.CoeffSamplesAz.Add(1000);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        s.Calibration.BacklashStepSamplesAlt.AddRange(legacyBacklash);
        return s;
    }

    private static Func<TppaWsResponse> Read(double alt)
        => () => new TppaAlignmentResponse { AzimuthError = 0.1, AltitudeError = alt, TotalError = Math.Sqrt(0.01 + alt * alt) };

    private static async Task<(List<string> log, LoopCompletedArgs result)>
        Run(FakeApaSerial serial, PluginSettings settings, params Func<TppaWsResponse>[] script)
    {
        var loop = new AlignmentLoop(serial, new ScriptedTppaClient(script), settings);
        var log  = new List<string>();
        loop.StatusChanged += log.Add;
        loop.Diagnostic    += log.Add;
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return (log, completed!);
    }

    [Fact]
    public async Task Reversal_TotalIsCompensationPlusResidual_SummedUntilAltResponds()
    {
        // The firmware remembers UP from an earlier session; this run's first move is DOWN.
        //   [0] +0.90' → DOWN 900st; the firmware adds its 1000st. ALT moves only 0.30' (< half of
        //       0.90') → residual 900 − 300 = 600st, still in dead travel.
        //   [1] +0.60' → DOWN 600st, same episode. Moves 0.55' (≥ half of 0.60') → residual 50st.
        //   [2] +0.05' → converged.  Total = 1000 + 600 + 50 = 1650st, one sample.
        var serial   = new FakeApaSerial { BacklashZ = 1000, AltDir = "UP" };
        var settings = S();
        var (_, result) = await Run(serial, settings, Read(0.90), Read(0.60), Read(0.05));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(new[] { "ALT DOWN 900", "ALT DOWN 600" }, serial.MoveLog);
        Assert.Contains("SET BACKLASH Z 1650", serial.SentCommands);
        Assert.Equal(1650, serial.BacklashZ);
        Assert.Equal(1650, Assert.Single(settings.Calibration.BacklashTotalStepsAlt), 3);
    }

    [Fact]
    public async Task FirmwareRemembersNoDirection_FirstMoveIsNotAReversal()
    {
        var serial = new FakeApaSerial { BacklashZ = 1000, AltDir = null };   // ALTDIR:NONE
        var (_, result) = await Run(serial, S(), Read(0.90), Read(0.05));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.DoesNotContain(serial.SentCommands, c => c.StartsWith("SET BACKLASH", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SameDirectionAsRemembered_IsNotSampled()
    {
        var serial   = new FakeApaSerial { BacklashZ = 1000, AltDir = "DOWN" };
        var settings = S();
        await Run(serial, settings, Read(0.90), Read(0.05));

        Assert.Equal(new[] { "ALT DOWN 900" }, serial.MoveLog);
        Assert.DoesNotContain(serial.SentCommands, c => c.StartsWith("SET BACKLASH", StringComparison.Ordinal));
        Assert.Empty(settings.Calibration.BacklashTotalStepsAlt);
    }

    [Fact]
    public async Task CompensationTooLarge_OvershootLowersIt()
    {
        //   [0] +0.90' → DOWN 900st + firmware 3000st. ALT crosses zero to −0.20': moved 1.10' →
        //       residual 900 − 1100 = −200st → total 2800st.
        //   [1] |−0.20'| is below the lowest level, but it got there by changing sign, so alg2
        //       rule 9 ends the iteration without converging and spends a restart certifying it.
        //       The fresh read then converges at the gate.
        var serial = new FakeApaSerial { BacklashZ = 3000, AltDir = "UP" };
        var (_, result) = await Run(serial, S(), Read(0.90), Read(-0.20), Read(-0.20));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Contains("SET BACKLASH Z 2800", serial.SentCommands);
    }

    [Fact]
    public async Task Overshoot_BeyondTheMovesOwnSteps_LowersTheTotalByAllOfIt()
    {
        //   [0] +0.90' → DOWN 900st + firmware 3000st. ALT crosses zero to −1.60': moved 2.50' →
        //       residual 900 − 2500 = −1600st → total 1400st. The old bound (−900, this move's
        //       steps) would have stopped it at 2100st: every overshooting reversal crept down by
        //       at most one move's worth (2026-09-25…28: 3774 → 3524 against ~2760–3350).
        //   [1] sign change → restart; the fresh read converges at the gate.
        var serial = new FakeApaSerial { BacklashZ = 3000, AltDir = "UP" };
        var (_, result) = await Run(serial, S(), Read(0.90), Read(-1.60), Read(0.05));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Contains("SET BACKLASH Z 1400", serial.SentCommands);
    }

    [Fact]
    public async Task FirmwareWithoutAltDir_LearningIsOff_AlignmentStillRuns()
    {
        // Firmware 1.0: GET BACKLASH has no ALTDIR, so the first move's compensation is unknowable.
        var serial = new FakeApaSerial { BacklashZ = 1000, AltDir = "UP", ReportsAltDir = false };
        var (log, result) = await Run(serial, S(), Read(0.90), Read(0.60), Read(0.05));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.DoesNotContain(serial.SentCommands, c => c.StartsWith("SET BACKLASH", StringComparison.Ordinal));
        Assert.Contains(log, s => s.Contains("needs firmware 1.1"));
    }

    [Fact]
    public async Task LegacyMixedSamples_AreDiscarded()
    {
        var settings = S(1719.4, 282.5, 229);
        var (log, _) = await Run(new FakeApaSerial { BacklashZ = 743 }, settings, Read(0.10));   // converged at the gate

        Assert.Empty(settings.Calibration.BacklashStepSamplesAlt);
        Assert.Contains(log, s => s.Contains("discarding 3 old samples"));
    }
}
