using AutoPolarAlign.NinaPlugin.Sequencer;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;
using AutoPolarAlign.Tests.Fakes;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// The sequencer item must stop TPPA however the run ends. TPPA runs in continuous mode, so
/// without the stop it keeps exposing and holding the camera for the rest of an unattended
/// sequence (2026-11-17: the item only closed the socket; the dock panel has stopped it since
/// 2026-06-16).
/// </summary>
[Collection("SettingsFile")]
public class SequenceRunTests
{
    // Same single-correction setup as TppaTimeoutTests: AZ 0.6' → one AZ move, then converged.
    private static PluginSettings S(int timeoutSeconds = 60)
    {
        var s = new PluginSettings
        {
            MaxIterations              = 3,
            MaxCorrectionsPerIteration = 5,
            LevelsArcsec               = new List<int> { 20, 60 },
            AggressivenessPercent      = 100,
            PostMoveResultsToSkip      = 0,
            PostMoveSettleReads        = 0,
            TpaaTimeoutSeconds         = timeoutSeconds,
        };
        s.Calibration.CoeffSamplesAz.Add(1000);
        s.Calibration.CoeffSamplesAlt.Add(1000);
        return s;
    }

    private static Func<TppaWsResponse> Now(double az, double alt)
        => () => new TppaAlignmentResponse { AzimuthError = az, AltitudeError = alt, TotalError = Math.Sqrt(az * az + alt * alt) };

    private static async Task Run(FakeApaSerial serial, ScriptedTppaClient tppa, PluginSettings settings,
                                  List<string> log, CancellationToken ct = default)
    {
        var run = SequenceRun.RunAsync(serial, tppa, settings, _ => { }, log.Add, ct);
        // A hang here is a bug: fail the test instead of the whole run.
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(TimeSpan.FromSeconds(10))));
        await run;
    }

    [Fact]
    public async Task Converged_StopsTppa_AndReturnsNormally()
    {
        var serial = new FakeApaSerial();
        var tppa   = new ScriptedTppaClient(new[] { Now(0.6, 0.1), Now(0.1, 0.1) });
        var log    = new List<string>();

        await Run(serial, tppa, S(), log);

        Assert.Equal(1, tppa.StopCalls);
        Assert.False(tppa.StopTokenWasCancelled);
        Assert.Equal(1, serial.HomeAzCalls);
        Assert.Contains(log, l => l.StartsWith("Converged"));
    }

    [Fact]
    public async Task AlreadyAligned_StopsTppa()
    {
        var tppa = new ScriptedTppaClient(new[] { Now(0.1, 0.1) });

        await Run(new FakeApaSerial(), tppa, S(), new List<string>());

        Assert.Equal(1, tppa.StopCalls);
    }

    [Fact]
    public async Task Error_StopsTppa_ThenThrowsSoNinaFailsTheInstruction()
    {
        // Clouded out: one reading, then nothing.
        var tppa = new ScriptedTppaClient(new[] { Now(0.6, 0.1) }) { HangWhenExhausted = true };
        var log  = new List<string>();

        var ex = await Assert.ThrowsAsync<Exception>(() => Run(new FakeApaSerial(), tppa, S(timeoutSeconds: 1), log));

        Assert.Contains("TPPA timeout", ex.Message);
        Assert.Equal(1, tppa.StopCalls);
        Assert.Contains(log, l => l.StartsWith("Error"));
    }

    [Fact]
    public async Task Cancelled_StopsTppa_WithAFreshToken_AndCancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        var serial = new FakeApaSerial { CancelOnMove = cts };
        var tppa   = new ScriptedTppaClient(new[] { Now(0.6, 0.1) }) { HangWhenExhausted = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Run(serial, tppa, S(), new List<string>(), cts.Token));

        Assert.Equal(1, tppa.StopCalls);
        Assert.False(tppa.StopTokenWasCancelled);   // the run's own token was cancelled; the stop's must not be
        Assert.Equal(0, serial.HomeAzCalls);
    }

    [Fact]
    public async Task StopFailure_IsLogged_AndDoesNotReplaceTheResult()
    {
        var tppa = new ScriptedTppaClient(new[] { Now(0.1, 0.1) }) { ThrowOnStop = new InvalidOperationException("socket gone") };
        var log  = new List<string>();

        await Run(new FakeApaSerial(), tppa, S(), log);

        Assert.Equal(1, tppa.StopCalls);
        Assert.Contains(log, l => l.Contains("TPPA stop failed: socket gone"));
        Assert.Contains(log, l => l.StartsWith("Converged"));
    }
}
