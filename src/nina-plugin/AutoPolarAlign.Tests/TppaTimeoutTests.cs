using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Item 17: every TPPA wait runs under <see cref="PluginSettings.TppaTimeoutSeconds"/>. A
/// clouded-out TPPA keeps the socket open and never publishes a result, so without a deadline the
/// run hangs until someone presses Stop (2026-09-15: 7 min, 166 failed solves).
/// </summary>
[Collection("SettingsFile")]
public class TppaTimeoutTests
{
    // Same single-correction setup as PostMoveReadTests: AZ 0.6' → one 600-step AZ move.
    private static PluginSettings S(int timeoutSeconds)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 3,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60 },
            AggressivenessPercent      = 100,
            PostMoveResultsToSkip      = 0,
            PostMoveSettleReads        = 0,
            TppaTimeoutSeconds         = timeoutSeconds,
        };
        s.Calibration.CoeffSamplesAz.Add(1000);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        return s;
    }

    private static Func<TppaWsResponse> Now(double az, double alt)
        => () => new TppaAlignmentResponse { AzimuthError = az, AltitudeError = alt, TotalError = Math.Sqrt(az * az + alt * alt) };

    private static Func<TppaWsResponse> SolveFailed()
        => () => new TppaProgressResponse { Status = "Plate solve failed. Retrying... 0 s / 1 s", Progress = 0.1 };

    private static async Task<(LoopCompletedArgs result, FakeApaSerial serial)> Run(ScriptedTppaClient tppa, int timeoutSeconds)
    {
        var serial = new FakeApaSerial();
        var loop   = new AlignmentLoop(serial, tppa, S(timeoutSeconds));
        LoopCompletedArgs? completed = null;
        loop.LoopCompleted += a => completed = a;

        // A hang here is the bug — fail the test instead of the whole run.
        var run = loop.RunAsync(CancellationToken.None);
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))));
        await run;

        Assert.NotNull(completed);
        return (completed!, serial);
    }

    [Fact]
    public async Task PostMoveMeasurement_NoResult_EndsAsErrorAfterTimeout()
    {
        // The correction is made, then TPPA only ever fails to solve.
        var tppa = new ScriptedTppaClient(new[] { Now(0.6, 0.1), SolveFailed(), SolveFailed() }) { HangWhenExhausted = true };

        var (result, serial) = await Run(tppa, timeoutSeconds: 1);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("TPPA timeout", result.ErrorMessage);
        Assert.Contains("#1.1 measurement", result.ErrorMessage);
        Assert.Equal(1, serial.TotalMoves);
        Assert.Equal(0, serial.HomeAzCalls);
    }

    [Fact]
    public async Task IterationStartMeasurement_NoResult_EndsAsErrorAfterTimeout()
    {
        var tppa = new ScriptedTppaClient(new[] { SolveFailed() }) { HangWhenExhausted = true };

        var (result, serial) = await Run(tppa, timeoutSeconds: 1);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("Iter 1 measurement", result.ErrorMessage);
        Assert.Equal(0, serial.TotalMoves);
    }

    [Fact]
    public async Task TppaStart_NoAcknowledgement_EndsAsError_NotAsCancellation()
    {
        // Before item 17 the start wait's own deadline surfaced as OperationCanceledException,
        // which RunAsync lets through — a timeout reported as if the user had pressed Stop.
        var tppa = new ScriptedTppaClient(Array.Empty<Func<TppaWsResponse>>()) { HangOnStart = true };

        var (result, _) = await Run(tppa, timeoutSeconds: 1);

        Assert.Equal(LoopStopReason.Error, result.Reason);
        Assert.Contains("TPPA start", result.ErrorMessage);
    }

    [Fact]
    public async Task UserCancel_IsStillCancellation_NotTimeout()
    {
        var tppa = new ScriptedTppaClient(Array.Empty<Func<TppaWsResponse>>()) { HangWhenExhausted = true };
        var loop = new AlignmentLoop(new FakeApaSerial(), tppa, S(timeoutSeconds: 60));
        bool completed = false;
        loop.LoopCompleted += _ => completed = true;
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => loop.RunAsync(cts.Token));
        Assert.False(completed);
    }
}
