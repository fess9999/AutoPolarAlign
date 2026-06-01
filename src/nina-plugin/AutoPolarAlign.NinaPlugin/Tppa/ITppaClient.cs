namespace AutoPolarAlign.NinaPlugin.Tppa;

public interface ITppaClient : IAsyncDisposable
{
    TppaStatus Status { get; }

    event Action<TppaStatus>?           StatusChanged;
    event Action<TppaProgressResponse>? ProgressReceived;

    /// <summary>
    /// Live stream of all incoming TPPA responses in arrival order.
    /// Apply <c>.WithCancellation(ct)</c> at the call site.
    /// Only one consumer at a time should enumerate this stream.
    /// </summary>
    IAsyncEnumerable<TppaWsResponse> Messages { get; }

    Task ConnectAsync(CancellationToken ct = default);
    Task StartAlignmentAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct = default);
}
