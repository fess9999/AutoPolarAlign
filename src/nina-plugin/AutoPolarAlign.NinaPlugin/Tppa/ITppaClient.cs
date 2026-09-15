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
    /// Set while motors are moving. Messages received meanwhile are still logged, tagged
    /// "[motors moving]": a plate solve failing on an exposure that overlapped a move is part of
    /// the evidence for the post-move skip (item 15), so it is no longer hidden. The name is
    /// historical — those failures were suppressed until 2026-09-10.
    /// </summary>
    bool SuppressLog { get; set; }

    Task ConnectAsync(CancellationToken ct = default);
    Task StartAlignmentAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct = default);

    /// <summary>
    /// Discard any messages already buffered in the channel (non-blocking). Used when TPPA is
    /// stopped. The alignment loop no longer drains after a move: a drain cannot remove the result
    /// of an exposure still in progress when the move finished, so the loop filters on
    /// <see cref="TppaWsResponse.ReceivedAt"/> instead.
    /// </summary>
    void DrainMessages();
}
