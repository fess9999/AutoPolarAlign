using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using AutoPolarAlign.NinaPlugin.Settings;

namespace AutoPolarAlign.NinaPlugin.Tppa;

/// <summary>
/// WebSocket client for TPPA via the NINA Advanced API.
/// Endpoint: ws://localhost:1888/v2/tppa
/// </summary>
public sealed class TppaWsClient : ITppaClient
{
    private ClientWebSocket?              _ws;
    private readonly PluginSettings       _settings;
    private Channel<TppaWsResponse>?      _channel;
    private CancellationTokenSource?      _pumpCts;
    private Task                          _pump = Task.CompletedTask;

    // ── Status ────────────────────────────────────────────────────────────────

    private TppaStatus _status = TppaStatus.Stopped;

    public TppaStatus Status => _status;

    public event Action<TppaStatus>?           StatusChanged;
    public event Action<TppaProgressResponse>? ProgressReceived;
    public event Action<string>?               LogMessage;

    public bool SuppressLog { get; set; }

    // Plate-solve failures are logged once per retry cycle, not once per countdown tick.
    private bool   _lastProgressWasFail;
    private double _lastProgress;

    private void SetStatus(TppaStatus status)
    {
        if (_status == status) return;
        _status = status;
        StatusChanged?.Invoke(status);
    }

    // ── Connect ───────────────────────────────────────────────────────────────

    public TppaWsClient(PluginSettings settings) => _settings = settings;

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await DisposeAsync();

        _channel = Channel.CreateUnbounded<TppaWsResponse>(
            new UnboundedChannelOptions { SingleWriter = true, SingleReader = false });
        _pumpCts = new CancellationTokenSource();
        _ws      = new ClientWebSocket();
        await _ws.ConnectAsync(new Uri(_settings.AdvancedApiUrl), ct);
        _pump    = Task.Run(() => PumpAsync(_pumpCts.Token));
    }

    public bool IsConnected => _ws?.State == WebSocketState.Open;

    // ── Message stream ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public IAsyncEnumerable<TppaWsResponse> Messages
        => _channel?.Reader.ReadAllAsync()
           ?? throw new InvalidOperationException("Not connected — call ConnectAsync first.");

    // ── Background pump ───────────────────────────────────────────────────────

    private async Task PumpAsync(CancellationToken ct)
    {
        var writer = _channel!.Writer;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var raw = await ReceiveAsync(ct);
                if (raw is null) break;
                var receivedAt = DateTime.Now;   // before parsing — post-move results are timed against this

                if (JsonNode.Parse(raw) is not JsonObject node) continue;

                int    statusCode = node["StatusCode"]?.GetValue<int>()    ?? 200;
                bool   success    = node["Success"]?.GetValue<bool>()      ?? true;
                string error      = node["Error"]?.GetValue<string>()      ?? "";

                // ── String acknowledgement ────────────────────────────────────
                if (node["Response"] is JsonValue scalar
                    && scalar.TryGetValue<string>(out var ack))
                {
                    if (ack.Contains("pause", StringComparison.OrdinalIgnoreCase))
                        SetStatus(TppaStatus.Paused);
                    _lastProgressWasFail = false;
                    LogMessage?.Invoke($"[TPPA WS] Ack: \"{ack}\" (status {statusCode})");
                    writer.TryWrite(new TppaAcknowledgeResponse
                    {
                        ReceivedAt = receivedAt,
                        Message    = ack,
                        StatusCode = statusCode,
                        Success    = success,
                        Error      = error,
                    });
                    continue;
                }

                if (node["Response"] is not JsonObject response) continue;

                // ── Progress update ───────────────────────────────────────────
                if (response["Status"] is not null)
                {
                    var progress = new TppaProgressResponse
                    {
                        ReceivedAt = receivedAt,
                        Status     = response["Status"]!.GetValue<string>(),
                        Progress   = response["Progress"]?.GetValue<double>() ?? 0,
                        StatusCode = statusCode,
                        Success    = success,
                        Error      = error,
                    };
                    SetStatus(progress.Progress >= 1.0 ? TppaStatus.Measuring : TppaStatus.InProgress);
                    bool isFail = !success || statusCode != 200 || !string.IsNullOrEmpty(error)
                                  || progress.Status.Contains("fail", StringComparison.OrdinalIgnoreCase);
                    // TPPA sends ~10 countdown ticks per failed solve; log the first tick of each
                    // retry cycle only (a new cycle starts when Progress drops back).
                    if (isFail && (!_lastProgressWasFail || progress.Progress < _lastProgress))
                        LogMessage?.Invoke(
                            $"[TPPA WS] Plate solve failed (status {statusCode})" +
                            $"{(SuppressLog ? " [motors moving]" : "")}: {progress.Status}");
                    _lastProgressWasFail = isFail;
                    _lastProgress        = progress.Progress;
                    ProgressReceived?.Invoke(progress);
                    writer.TryWrite(progress);
                    continue;
                }

                // ── Alignment result ──────────────────────────────────────────
                if (response["AzimuthError"] is not null)
                {
                    // Raw API values are in degrees — convert to arcminutes here so the
                    // rest of the pipeline (TppaResult, AlignmentLoop, Dms.Format) works
                    // in arcminutes throughout.
                    var azDeg  = response["AzimuthError"]!.GetValue<double>();
                    var altDeg = response["AltitudeError"]!.GetValue<double>();
                    var totDeg = response["TotalError"]!.GetValue<double>();
                    var az  = azDeg  * 60.0;
                    var alt = altDeg * 60.0;
                    var tot = totDeg * 60.0;
                    _lastProgressWasFail = false;
                    LogMessage?.Invoke(
                        $"[TPPA WS] Result (status {statusCode}){(SuppressLog ? " [motors moving]" : "")}: " +
                        $"AZ {az:+0.00;-0.00}'  ALT {alt:+0.00;-0.00}'  Total {tot:F2}'  raw={raw}");
                    writer.TryWrite(new TppaAlignmentResponse
                    {
                        ReceivedAt    = receivedAt,
                        AzimuthError  = az,
                        AltitudeError = alt,
                        TotalError    = tot,
                        StatusCode    = statusCode,
                        Success       = success,
                        Error         = error,
                    });
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) { }
        finally
        {
            writer.TryComplete();
        }
    }

    // ── Run one alignment ─────────────────────────────────────────────────────

    public async Task StartAlignmentAsync(CancellationToken ct)
    {
        if (!IsConnected) await ConnectAsync(ct);

        if (Status != TppaStatus.Stopped)
            await StopAlignmentAsync(ct);

        var filterName = _settings.TppaFilterName;
        var request = new TppaStartRequest
        {
            ExposureTime = _settings.ExposureSeconds,
            Gain         = _settings.Gain,
            Binning      = _settings.Binning,
            AzDegrees    = _settings.TppaAzimuthDeg,
            AltDegrees   = _settings.TppaAltitudeDeg,
            FilterName   = string.IsNullOrEmpty(filterName) || filterName == "Current" ? null : filterName,
        };
        var payload = JsonSerializer.Serialize(request);
        LogMessage?.Invoke($"[TPPA WS] Start request: {payload}");
        await SendAsync(payload, ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TppaTimeoutSeconds));

        // Phase 1: wait for start acknowledgement string.
        await foreach (var msg in Messages.WithCancellation(timeout.Token))
        {
            if (msg is TppaAcknowledgeResponse) break;
        }

        // Phase 2: wait for measuring state (progress ≥ 1).
        await foreach (var msg in Messages.WithCancellation(timeout.Token))
        {
            if (msg is TppaProgressResponse { Progress: >= 1.0 }) break;
        }
    }

    // ── Drain ─────────────────────────────────────────────────────────────────

    public void DrainMessages()
    {
        if (_channel is null) return;
        while (_channel.Reader.TryRead(out _)) { }
    }

    // ── Stop ─────────────────────────────────────────────────────────────────

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return;
        await StopAlignmentAsync(ct);
    }

    private async Task StopAlignmentAsync(CancellationToken ct)
    {
        await SendAsync(JsonSerializer.Serialize(new TppaStopRequest()), ct);

        // Phase 1: wait for the "stopped procedure" ack.
        // Phase 2: after the ack, wait for a progress message (confirms TPPA finished any
        // in-progress camera capture and released the camera) with a timeout.
        // If no progress arrives within ExposureSeconds+2s, TPPA stopped cleanly.
        bool gotAck = false;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            await foreach (var msg in Messages.WithCancellation(cts.Token))
            {
                if (!gotAck)
                {
                    if (msg is TppaAcknowledgeResponse)
                    {
                        gotAck = true;
                        cts.CancelAfter(TimeSpan.FromSeconds(_settings.ExposureSeconds + 2.0));
                    }
                    continue;
                }
                if (msg is TppaProgressResponse)
                    break;  // TPPA signalled state change — camera released
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Timeout after ack — TPPA stopped cleanly with no further messages
        }

        SetStatus(TppaStatus.Stopped);
        DrainMessages();
    }

    // ── WebSocket helpers ─────────────────────────────────────────────────────

    private async Task SendAsync(string payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(payload);
        await _ws!.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    private async Task<string?> ReceiveAsync(CancellationToken ct)
    {
        var buffer = new byte[16384];
        using var ms = new System.IO.MemoryStream();

        while (true)
        {
            var result = await _ws!.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage) break;
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async ValueTask DisposeAsync()
    {
        _pumpCts?.Cancel();

        if (_ws is not null)
        {
            try
            {
                if (_ws.State == WebSocketState.Open)
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "", CancellationToken.None);
            }
            catch { }
            _ws.Dispose();
            _ws = null;
        }

        try { await _pump; } catch { }
        _pump = Task.CompletedTask;

        _pumpCts?.Dispose();
        _pumpCts = null;
        _channel = null;

        SetStatus(TppaStatus.Stopped);
    }
}
