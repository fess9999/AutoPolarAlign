using System.Runtime.CompilerServices;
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

    public TppaStatus Status => TppaStatus.Stopped;
    public event Action<TppaStatus>?           StatusChanged;
    public event Action<TppaProgressResponse>? ProgressReceived;

    public SequentialTppaClient(IEnumerable<TppaResult> results)
        => _results = new Queue<TppaResult>(results);

    public Task ConnectAsync(CancellationToken ct = default) => Task.CompletedTask;

    /// <inheritdoc/>
    public IAsyncEnumerable<TppaWsResponse> Messages => DequeueAsync();

    public bool SuppressLog { get; set; }

    private async IAsyncEnumerable<TppaWsResponse> DequeueAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        while (_results.TryDequeue(out var r))
        {
            ct.ThrowIfCancellationRequested();
            yield return new TppaAlignmentResponse
            {
                AzimuthError  = r.AzDirection  == "L"  ? r.AzimuthError  : -r.AzimuthError,
                AltitudeError = r.AltDirection == "UP" ? r.AltitudeError : -r.AltitudeError,
                TotalError    = r.TotalError,
            };
        }
    }

    /// <summary>
    /// No-op — the alignment result flows through <see cref="Messages"/>.
    /// </summary>
    public Task StartAlignmentAsync(CancellationToken ct) => Task.CompletedTask;

    public Task StopAsync(CancellationToken ct = default) => Task.CompletedTask;

    public void DrainMessages() { }  // queue is demand-driven; nothing to drain in tests

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
