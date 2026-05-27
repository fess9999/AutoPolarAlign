using AutoPolarAlign.NinaPlugin.Tpaa;

namespace AutoPolarAlign.Tests.Fakes;

/// <summary>
/// ITpaaClient that returns a pre-programmed sequence of TpaaResults.
/// Throws InvalidOperationException if the queue is exhausted — a failing test
/// is clearer than a silent hang.
/// </summary>
public sealed class SequentialTpaaClient : ITpaaClient
{
    private readonly Queue<TpaaResult> _results;

    public event Action<TpaaProgressEvent>? ProgressReceived;

    public SequentialTpaaClient(IEnumerable<TpaaResult> results)
        => _results = new Queue<TpaaResult>(results);

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    public Task<TpaaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!_results.TryDequeue(out var r))
            throw new InvalidOperationException(
                "SequentialTpaaClient: no more results — add more to the queue.");
        return Task.FromResult(r);
    }

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
