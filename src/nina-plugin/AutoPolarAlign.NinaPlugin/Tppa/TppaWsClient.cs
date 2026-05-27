using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutoPolarAlign.NinaPlugin.Settings;

namespace AutoPolarAlign.NinaPlugin.Tppa;

/// <summary>
/// WebSocket client for TPPA via the NINA Advanced API.
/// Endpoint: ws://localhost:1888/v2/tppa
/// </summary>
public sealed class TppaWsClient : ITppaClient
{
    private ClientWebSocket? _ws;
    private readonly PluginSettings _settings;

    public event Action<TppaProgressEvent>? ProgressReceived;

    public TppaWsClient(PluginSettings settings) => _settings = settings;

    // ── Connect ───────────────────────────────────────────────────────────────

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        await DisposeAsync();
        _ws = new ClientWebSocket();
        await _ws.ConnectAsync(new Uri(_settings.AdvancedApiUrl), ct);
    }

    public bool IsConnected =>
        _ws?.State == WebSocketState.Open;

    // ── Run one alignment ─────────────────────────────────────────────────────

    /// <summary>
    /// Sends start-alignment (ManualMode=true so TPPA does not command the mount),
    /// reads messages until AzimuthError is present in the response object.
    /// Progress events are raised via <see cref="ProgressReceived"/>.
    /// </summary>
    public async Task<TppaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!IsConnected) await ConnectAsync(ct);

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

        while (true)
        {
            var msg = await ReceiveAsync(timeout.Token);
            if (msg is null) throw new InvalidOperationException("WebSocket closed unexpectedly.");

            // Top-level message must be a JSON object.
            if (JsonNode.Parse(msg) is not JsonObject node) continue;

            // "Response" is absent, null, or a non-object scalar (e.g. "started procedure")
            // on process-confirmation messages — skip those.
            if (node["Response"] is not JsonObject response) continue;

            // ── Alignment error result ────────────────────────────────────────
            // Schema: { "AzimuthError": <signed double>, "AltitudeError": <signed double>,
            //           "TotalError": <double> }
            // No separate direction fields: positive value = "L" / "UP", negative = "R" / "DOWN".
            if (response["AzimuthError"] is not null)
            {
                double rawAz  = response["AzimuthError"]!.GetValue<double>();
                double rawAlt = response["AltitudeError"]!.GetValue<double>();

                return new TppaResult
                {
                    AzimuthError  = Math.Abs(rawAz),
                    AltitudeError = Math.Abs(rawAlt),
                    TotalError    = response["TotalError"]!.GetValue<double>(),
                    AzDirection   = rawAz  >= 0 ? "L" : "R",
                    AltDirection  = rawAlt >= 0 ? "UP" : "DOWN",
                };
            }

            // ── Progress update ───────────────────────────────────────────────
            // Schema: { "Status": "Moving to next point", "Progress": 0.75 }
            if (response["Status"] is not null)
            {
                ProgressReceived?.Invoke(new TppaProgressEvent
                {
                    Status   = response["Status"]!.GetValue<string>(),
                    Progress = response["Progress"]?.GetValue<double>() ?? 0
                });
            }
        }
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return;
        await SendAsync(JsonSerializer.Serialize(new TppaStopRequest()), ct);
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
    }
}
