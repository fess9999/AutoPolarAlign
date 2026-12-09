using System.Runtime.CompilerServices;
using AutoPolarAlign.NinaPlugin.Tppa;

namespace AutoPolarAlign.Tests.Fakes;

/// <summary>
/// ITppaClient that yields a scripted sequence of raw TPPA messages, each built at the moment it
/// is read — so a message's <see cref="TppaWsResponse.ReceivedAt"/> is "now" unless the script
/// sets it. Unlike <see cref="SequentialTppaClient"/> it takes signed API values directly
/// (AzimuthError &gt; 0 needs L, AltitudeError &gt; 0 needs DOWN) and can carry progress messages.
/// </summary>
public sealed class ScriptedTppaClient : ITppaClient
{
    private readonly Queue<Func<TppaWsResponse>> _script;

    public ScriptedTppaClient(IEnumerable<Func<TppaWsResponse>> script) => _script = new(script);

    public TppaStatus Status => TppaStatus.Stopped;
    public event Action<TppaStatus>?           StatusChanged    { add { } remove { } }
    public event Action<TppaProgressResponse>? ProgressReceived { add { } remove { } }
    public bool SuppressLog { get; set; }

    /// <summary>
    /// When the script runs out, block until cancelled instead of closing the stream — the shape
    /// of a clouded-out TPPA, which keeps the socket open and never publishes a result.
    /// </summary>
    public bool HangWhenExhausted { get; init; }

    public IAsyncEnumerable<TppaWsResponse> Messages => ReadAsync();

    private async IAsyncEnumerable<TppaWsResponse> ReadAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        while (_script.TryDequeue(out var make))
        {
            await Task.Yield();
            yield return make();
        }
        if (HangWhenExhausted)
            await Task.Delay(Timeout.Infinite, ct);
    }

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>StartAlignmentAsync never sees TPPA's acknowledgement and blocks until cancelled.</summary>
    public bool HangOnStart { get; init; }

    public Task StartAlignmentAsync(CancellationToken ct)
        => HangOnStart ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
    /// <summary>How many times StopAsync was called, and whether its token was already cancelled each time.</summary>
    public int StopCalls { get; private set; }
    public bool StopTokenWasCancelled { get; private set; }

    /// <summary>Test hook: StopAsync throws this, as a dropped socket would.</summary>
    public Exception? ThrowOnStop { get; init; }

    public Task StopAsync(CancellationToken ct = default)
    {
        StopCalls++;
        StopTokenWasCancelled |= ct.IsCancellationRequested;
        return ThrowOnStop is null ? Task.CompletedTask : Task.FromException(ThrowOnStop);
    }
    public void DrainMessages() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
