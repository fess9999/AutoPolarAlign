using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// The data the logs carry for working out consecutive pushes and reversals (2026-10-13): firmware
/// 1.2's approach/clear steps and screw positions, settle reads after each move, one [push #I.K]
/// line per correction and one [restart Iter N] line per TPPA restart.
/// </summary>
[Collection("SettingsFile")]
public class DataLoggingTests
{
    // ── Firmware 1.2 lines ────────────────────────────────────────────────────

    [Fact]
    public void Field_ReadsSignedIntegers_AndNullWhenAbsent()
    {
        const string start = "DBG:AZ:START:pushTouch=1,retractTouch=0,X=-42278,Y=34829";

        Assert.Equal(-42278, ApaSerial.Field(start, "X="));
        Assert.Equal(34829,  ApaSerial.Field(start, "Y="));
        Assert.Equal(7607,   ApaSerial.Field("DBG:AZ:CLEAR:steps=7607", "steps="));
        Assert.Null(ApaSerial.Field("DBG:AZ:START:pushTouch=1,retractTouch=0", "X="));   // firmware 1.1
    }

    [Theory]
    [InlineData("TOUCH L",                "L")]   // firmware 1.1
    [InlineData("RELEASE R",              "R")]
    [InlineData("TOUCH R X:-123 Y:456",   "R")]   // firmware 1.2
    [InlineData("RELEASE L X:31147 Y:-5", "L")]
    public void TouchSide_IsTheSecondToken(string line, string side)
        => Assert.Equal(side, ApaSerial.TouchSide(line));

    // ── In the loop ───────────────────────────────────────────────────────────

    // Levels 20" 60": < 0.333' converged, < 1', above. ALT 0.1' converged throughout. AZ on the
    // legacy ratio 1000 st/' (no take-up) at 100 %, so 0.6' → 600 steps.
    private static PluginSettings S(int settle)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 3,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60 },
            AggressivenessPercent      = 100,
            PostMoveResultsToSkip      = 0,
            PostMoveSettleReads        = settle,
        };
        s.Calibration.CoeffSamplesAz.Add(1000);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        return s;
    }

    private static Func<TppaWsResponse> Now(double az)
        => () => new TppaAlignmentResponse { AzimuthError = az, AltitudeError = 0.1, TotalError = Math.Sqrt(az * az + 0.01) };

    private static async Task<(FakeApaSerial serial, List<string> log, LoopCompletedArgs result)>
        Run(int settle, FakeApaSerial serial, params Func<TppaWsResponse>[] script)
    {
        var loop = new AlignmentLoop(serial, new ScriptedTppaClient(script), S(settle));
        var log  = new List<string>();
        loop.Diagnostic    += log.Add;
        loop.StatusChanged += log.Add;
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return (serial, log, completed!);
    }

    [Fact]
    public async Task SettleReads_AreLogged_AndTheLastIsTheReading()
    {
        // The accepted read says 0.5' (would need another correction); the mount keeps going and
        // the second settle read says 0.1' — that one is used, so the run converges on one move.
        var (serial, log, result) = await Run(2, new FakeApaSerial(),
            Now(0.6),    // [0] iteration start
            Now(0.5),    // [1] ACCEPT
            Now(0.3),    // [2] SETTLE 1/2
            Now(0.1));   // [3] SETTLE 2/2 → the reading

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Contains(log, s => s.Contains("SETTLE 1/2") && s.Contains("ΔAZ -0.200'"));
        Assert.Contains(log, s => s.Contains("SETTLE 2/2") && s.Contains("ΔAZ -0.400'"));
    }

    [Fact]
    public async Task SettleReads0_TheAcceptedReadIsUsed()
    {
        var (serial, log, _) = await Run(0, new FakeApaSerial(), Now(0.6), Now(0.5), Now(0.1));

        Assert.Equal(2, serial.TotalMoves);   // 0.5' believed → a second correction
        Assert.DoesNotContain(log, s => s.Contains("SETTLE"));
    }

    [Fact]
    public async Task PushLine_CarriesThePlanTheFirmwareTraceAndTheReadings()
    {
        var serial = new FakeApaSerial { LastAzTrace = new AzMoveTrace(7607, 9647, 1, 2, 3, 4) };

        var (_, log, _) = await Run(0, serial, Now(0.6), Now(0.1));

        var line = Assert.Single(log, s => s.StartsWith("[push #1.1]", StringComparison.Ordinal));
        Assert.Contains("AZ L 600st  pushTouch=1  clear 7607  contact 9647  X 1→3  Y 2→4", line);
        Assert.Contains("AZ +0.600' (fresh) → +0.100'", line);
        Assert.Contains("take-up 0 (model) + 1000.0×0.60' → expect 0.60', moved +0.50' = 0.83×", line);
        Assert.Contains("ALT DOWN 0st +0.100' → +0.100'", line);
        Assert.EndsWith("retract screw touching", line);   // clear 7607: the retract screw was on the rod
    }

    [Fact]
    public async Task RestartLine_ShowsTheJumpInTheLastPushDirection()
    {
        // 1.5' (band 3) → 0.8' crosses 1.0' → iteration 2 opens at 0.7': 0.1' further L, with nothing
        // commanded. Then 0.7' → 0.1' converges.
        var (_, log, result) = await Run(0, new FakeApaSerial(), Now(1.5), Now(0.8), Now(0.7), Now(0.1));

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Contains(log, s => s.StartsWith("[restart Iter 2] AZ +0.800' → +0.700', +0.100' in the last push's direction (L)",
                                               StringComparison.Ordinal));
        Assert.Contains(log, s => s.StartsWith("[push #2.1]", StringComparison.Ordinal) && s.Contains("(fresh)"));
    }
}
