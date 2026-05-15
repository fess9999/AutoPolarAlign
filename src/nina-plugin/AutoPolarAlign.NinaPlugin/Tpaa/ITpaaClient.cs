namespace AutoPolarAlign.NinaPlugin.Tpaa;

public interface ITpaaClient : IAsyncDisposable
{
    event Action<TpaaProgressEvent>? ProgressReceived;
    Task ConnectAsync(CancellationToken ct = default);
    Task<TpaaResult> RunOneAlignmentAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct = default);
}
