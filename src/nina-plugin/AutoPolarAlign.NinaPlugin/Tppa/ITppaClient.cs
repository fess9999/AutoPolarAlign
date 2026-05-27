namespace AutoPolarAlign.NinaPlugin.Tppa;

public interface ITppaClient : IAsyncDisposable
{
    event Action<TppaProgressEvent>? ProgressReceived;
    Task ConnectAsync(CancellationToken ct = default);
    Task<TppaResult> RunOneAlignmentAsync(CancellationToken ct);
    Task StopAsync(CancellationToken ct = default);
}
