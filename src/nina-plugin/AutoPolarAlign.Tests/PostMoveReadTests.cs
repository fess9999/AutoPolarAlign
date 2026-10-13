using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Post-move read policy — the TEMPORARY item-15 workaround. TPPA starts its next exposure the
/// moment it publishes the result a move was fired from, so the first result received after
/// DONE measures a mount that was still moving and must not be used.
/// </summary>
[Collection("SettingsFile")]
public class PostMoveReadTests
{
    // Levels 20" 60" and coefficients pre-seeded, so each scenario is a single AZ correction of
    // 600 steps: AZ 0.6' sits in band 2 (target 0.333') and 0.6' × 1000 × 100% = 600, while ALT
    // 0.1' is in band 1 and converged from the start. A read of 0.1'/0.1' afterwards converges.
    private static PluginSettings S(int skip)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 3,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60 },
            AggressivenessPercent      = 100,
            PostMoveResultsToSkip      = skip,
            PostMoveSettleReads        = 0,
        };
        s.Calibration.CoeffSamplesAz.Add(1000);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        return s;
    }

    // A result received "now" — i.e. when the loop reads it, which is after the move's DONE.
    private static Func<TppaWsResponse> Now(double az, double alt)
        => () => new TppaAlignmentResponse { AzimuthError = az, AltitudeError = alt, TotalError = Math.Sqrt(az * az + alt * alt) };

    // A result that came off the socket while the motors were still running.
    private static Func<TppaWsResponse> DuringMove(double az, double alt)
        => () => new TppaAlignmentResponse
        {
            AzimuthError = az, AltitudeError = alt, TotalError = Math.Sqrt(az * az + alt * alt),
            ReceivedAt   = DateTime.MinValue,
        };

    private static Func<TppaWsResponse> SolveFailedNow()
        => () => new TppaProgressResponse { Status = "Plate solve failed. Retrying... 0 s / 1 s", Progress = 0.1 };

    private static (AlignmentLoop loop, FakeApaSerial serial, List<string> log)
        Build(int skip, params Func<TppaWsResponse>[] script)
    {
        var serial = new FakeApaSerial();
        var loop   = new AlignmentLoop(serial, new ScriptedTppaClient(script), S(skip));
        var log    = new List<string>();
        loop.Diagnostic    += log.Add;
        loop.StatusChanged += log.Add;
        return (loop, serial, log);
    }

    private static async Task<LoopCompletedArgs> Run(AlignmentLoop loop)
    {
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;
        await loop.RunAsync(CancellationToken.None);
        Assert.NotNull(completed);
        return completed!;
    }

    [Fact]
    public async Task Skip1_FirstResultAfterDoneIsNotUsed_SecondIs()
    {
        // Also proves the iteration-start read is never skipped: if it were, [1] would become the
        // initial read, [2] would be skipped and the stream would run out → Error, not Converged.
        var (loop, serial, log) = Build(1,
            Now(0.6, 0.1),    // [0] iteration start
            Now(0.6, 0.1),    // [1] first after DONE — overlapped exposure, still shows the old error
            Now(0.1, 0.1));   // [2] second after DONE — the real post-move position

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Contains(log, s => s.Contains("SKIP 1/1"));
        Assert.Contains(log, s => s.Contains("ACCEPT"));
        Assert.Contains(log, s => s.Contains("skipped 1") && s.Contains("ΔAZ -0.50'"));
    }

    [Fact]
    public async Task Skip0_FirstResultAfterDoneIsUsed()
    {
        // Old behaviour: the unchanged overlapped read is believed, costing a second correction.
        var (loop, serial, log) = Build(0, Now(0.6, 0.1), Now(0.6, 0.1), Now(0.1, 0.1));

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(2, serial.TotalMoves);
        Assert.DoesNotContain(log, s => s.Contains("SKIP"));
    }

    [Fact]
    public async Task ResultReceivedBeforeDone_IsDiscarded_EvenWithSkip0()
    {
        var (loop, serial, log) = Build(0, Now(0.6, 0.1), DuringMove(0.6, 0.1), Now(0.1, 0.1));

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Contains(log, s => s.Contains("DISCARD") && s.Contains("before DONE"));
        Assert.Contains(log, s => s.Contains("discarded-before-DONE 1"));
    }

    [Fact]
    public async Task IterationStart_ResultReceivedBeforeRestart_IsDiscarded()
    {
        // Item 16: the channel is buffered, so a result from the previous TPPA session can still be
        // queued when an iteration starts. Here that stale read is under the lowest level — believed,
        // it would grant convergence by itself (alg2 rule 6) with 0 moves.
        var (loop, serial, log) = Build(0,
            DuringMove(0.1, 0.1),   // [0] received before the restart — stale, must not be used
            Now(0.6, 0.1),          // [1] the real iteration-start read
            Now(0.1, 0.1));         // [2] after the correction

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Contains(log, s => s.Contains("[iter-start Iter 1] DISCARD") && s.Contains("before restart"));
    }

    [Fact]
    public async Task SolveFailureAfterDone_WaivesTheSkip()
    {
        // TPPA re-exposes after a failed solve, so once one fails after DONE the next result's
        // exposure began after the move and is used as is. Over 38 logged corrections the skip
        // removed ≤0.08' every time a solve had failed after DONE (2026-09-25…28).
        var (loop, serial, log) = Build(1, Now(0.6, 0.1), SolveFailedNow(), Now(0.1, 0.1));

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Contains(log, s => s.Contains("NOT skipped"));
        Assert.Contains(log, s => s.Contains("solve-failures-after-DONE 1") && s.Contains("skipped 0"));
    }

    [Fact]
    public async Task SolveFailureBeforeDone_DoesNotWaiveTheSkip()
    {
        // A failure while the motors were still running says nothing about the exposure after it,
        // which may still have started before DONE — the skip stands.
        var (loop, serial, log) = Build(1,
            Now(0.6, 0.1),
            () => new TppaProgressResponse { Status = "Plate solve failed. Retrying... 0 s / 1 s", Progress = 0.1, ReceivedAt = DateTime.MinValue },
            Now(0.6, 0.1),
            Now(0.1, 0.1));

        var result = await Run(loop);

        Assert.Equal(LoopStopReason.Converged, result.Reason);
        Assert.Equal(1, serial.TotalMoves);
        Assert.DoesNotContain(log, s => s.Contains("NOT skipped"));
        Assert.Contains(log, s => s.Contains("SKIP 1/1"));
    }
}
