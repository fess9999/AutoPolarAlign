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
                    LogMessage?.Invoke($"[TPPA WS] Ack: \"{ack}\" (status {statusCode})");
                    writer.TryWrite(new TppaAcknowledgeResponse
                    {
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
                        Status     = response["Status"]!.GetValue<string>(),
                        Progress   = response["Progress"]?.GetValue<double>() ?? 0,
                        StatusCode = statusCode,
                        Success    = success,
                        Error      = error,
                    };
                    SetStatus(progress.Progress >= 1.0 ? TppaStatus.Measuring : TppaStatus.InProgress);
                    LogMessage?.Invoke($"[TPPA WS] Progress: {progress.Progress:P0} — {progress.Status}");
                    ProgressReceived?.Invoke(progress);
                    writer.TryWrite(progress);
                    continue;
                }

                // ── Alignment result ──────────────────────────────────────────
                if (response["AzimuthError"] is not null)
                {
                    var az  = response["AzimuthError"]!.GetValue<double>();
                    var alt = response["AltitudeError"]!.GetValue<double>();
                    var tot = response["TotalError"]!.GetValue<double>();
                    LogMessage?.Invoke(
                        $"[TPPA WS] Result (status {statusCode}): " +
                        $"AZ {az:+0.000;-0.000}'  ALT {alt:+0.000;-0.000}'  Total {tot:F3}'");
                    writer.TryWrite(new TppaAlignmentResponse
                    {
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

        var request = new TppaStartRequest
        {
            ExposureTime = _settings.ExposureSeconds,
            Gain         = _settings.Gain,
            Binning      = _settings.Binning,
            AzDegrees    = _settings.TpaaAzimuthDeg,
            AltDegrees   = _settings.TpaaAltitudeDeg
        };
        await SendAsync(JsonSerializer.Serialize(request), ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_settings.TpaaTimeoutSeconds));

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

    // ── Stop ─────────────────────────────────────────────────────────────────

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return;
        await StopAlignmentAsync(ct);
    }

    private async Task StopAlignmentAsync(CancellationToken ct)
    {
        await SendAsync(JsonSerializer.Serialize(new TppaStopRequest()), ct);

        bool gotAck = false;
        await foreach (var msg in Messages.WithCancellation(ct))
        {
            if (!gotAck)
            {
                if (msg is TppaAcknowledgeResponse) gotAck = true;
                continue;
            }
            if (msg is TppaProgressResponse)
            {
                SetStatus(TppaStatus.Stopped);
                return;
            }
        }

        SetStatus(TppaStatus.Stopped);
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
