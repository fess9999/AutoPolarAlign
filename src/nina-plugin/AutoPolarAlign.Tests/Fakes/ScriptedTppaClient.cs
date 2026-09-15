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

    public IAsyncEnumerable<TppaWsResponse> Messages => ReadAsync();

    private async IAsyncEnumerable<TppaWsResponse> ReadAsync()
    {
        while (_script.TryDequeue(out var make))
        {
            await Task.Yield();
            yield return make();
        }
    }

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task StartAlignmentAsync(CancellationToken ct)    => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct = default)    => Task.CompletedTask;
    public void DrainMessages() { }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
