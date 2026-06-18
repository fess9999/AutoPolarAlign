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

    /// <summary>
    /// When true the client suppresses intermediate plate-solve failure log messages.
    /// Set while motors are moving — those failures are expected and add noise.
    /// </summary>
    bool SuppressLog { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task StartAlignmentAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct = default);

    /// <summary>
    /// Discard any messages already buffered in the channel (non-blocking).
    /// Call this immediately after a motor move completes to discard stale
    /// TPPA results that arrived during the move.
    /// </summary>
    void DrainMessages();
}
