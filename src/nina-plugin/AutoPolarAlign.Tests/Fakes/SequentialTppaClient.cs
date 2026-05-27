using AutoPolarAlign.NinaPlugin.Tppa;

namespace AutoPolarAlign.Tests.Fakes;

/// <summary>
/// ITppaClient that returns a pre-programmed sequence of TppaResults.
/// Throws InvalidOperationException if the queue is exhausted — a failing test
/// is clearer than a silent hang.
/// </summary>
public sealed class SequentialTppaClient : ITppaClient
{
    private readonly Queue<TppaResult> _results;

    public event Action<TppaProgressEvent>? ProgressReceived;

    public SequentialTppaClient(IEnumerable<TppaResult> results)
        => _results = new Queue<TppaResult>(results);

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<TppaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!_results.TryDequeue(out var r))
            throw new InvalidOperationException(
                "SequentialTppaClient: no more results — add more to the queue.");
        return Task.FromResult(r);
    }

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
