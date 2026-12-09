using AutoPolarAlign.NinaPlugin.Alignment;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using AutoPolarAlign.NinaPlugin.Tppa;

namespace AutoPolarAlign.NinaPlugin.Sequencer;

/// <summary>
/// The sequencer item's run, kept free of NINA types so the tests can drive it with fakes.
/// </summary>
public static class SequenceRun
{
    /// <summary>How long the run waits for TPPA to acknowledge the stop. Same as the dock panel.</summary>
    public static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Runs one alignment and always stops TPPA afterwards. That covers convergence,
    /// MaxIterations, an error and cancellation alike.
    /// </summary>
    /// <remarks>
    /// TPPA runs in continuous mode: after the loop's last measurement it keeps exposing and
    /// solving until it is told to stop, holding the camera. The dock panel has stopped it in its
    /// <c>finally</c> since 2026-06-16. This item didn't until 2026-11-17, and only closed the
    /// socket, which would have left the camera busy for the rest of an unattended sequence.
    /// </remarks>
    /// <exception cref="Exception">The loop ended in <see cref="LoopStopReason.Error"/>, so NINA fails the instruction.</exception>
    public static async Task RunAsync(
        IApaSerial serial, ITppaClient tppa, PluginSettings settings,
        Action<string> status, Action<string>? log, CancellationToken ct)
    {
        var loop = new AlignmentLoop(serial, tppa, settings);
        LoopCompletedArgs? completed = null;

        loop.StatusChanged      += s => { status(s); log?.Invoke(s); };
        loop.Diagnostic         += s => log?.Invoke(s);
        loop.IterationCompleted += r => status($"Iteration {r.Iteration}: {r.ErrorAfter:F2} arcmin  ×{r.ImprovementFactor:F1}");
        loop.LoopCompleted      += a => completed = a;

        try
        {
            await tppa.ConnectAsync(ct);
            await loop.RunAsync(ct);
        }
        finally
        {
            // Own token: the run's token may already be cancelled, and the stop must still go out.
            using var stopCts = new CancellationTokenSource(StopTimeout);
            try
            {
                await tppa.StopAsync(stopCts.Token);
                log?.Invoke("TPPA stopped.");
            }
            catch (Exception ex)
            {
                log?.Invoke($"TPPA stop failed: {ex.Message}");
            }
        }

        if (completed is null) return;
        log?.Invoke(completed.Reason switch
        {
            LoopStopReason.Converged     => $"Converged: {completed.FinalError:F2}' after {completed.Iterations} iteration(s).",
            LoopStopReason.MaxIterations => $"MaxIterations ({completed.Iterations}) reached: {completed.FinalError:F2}' left.",
            LoopStopReason.Error         => $"Error: {completed.ErrorMessage}",
            _                            => $"Ended: {completed.Reason}",
        });

        if (completed.Reason == LoopStopReason.Error)
            throw new Exception($"AutoPolarAlign: {completed.ErrorMessage}");
    }
}
