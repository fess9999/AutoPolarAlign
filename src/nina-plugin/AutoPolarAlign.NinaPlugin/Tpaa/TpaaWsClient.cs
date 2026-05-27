using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AutoPolarAlign.NinaPlugin.Settings;

namespace AutoPolarAlign.NinaPlugin.Tpaa;

/// <summary>
/// WebSocket client for TPAA via the NINA Advanced API.
/// Endpoint: ws://localhost:1888/v2/tppa
/// </summary>
public sealed class TpaaWsClient : ITpaaClient
{
    private ClientWebSocket? _ws;
    private readonly PluginSettings _settings;

    public event Action<TpaaProgressEvent>? ProgressReceived;

    public TpaaWsClient(PluginSettings settings) => _settings = settings;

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
    /// Sends start-alignment, reads messages until AzimuthError is present in response.
    /// Progress events are raised via <see cref="ProgressReceived"/>.
    /// </summary>
    public async Task<TpaaResult> RunOneAlignmentAsync(CancellationToken ct)
    {
        if (!IsConnected) await ConnectAsync(ct);

        var request = new TpaaStartRequest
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

            // Guard: only object nodes carry keyed fields — arrays/values are skipped.
            if (JsonNode.Parse(msg) is not JsonObject node) continue;
            var response = node["Response"];
            if (response is null) continue;

            if (response["AzimuthError"] is not null)
            {
                return new TpaaResult
                {
                    AzimuthError  = response["AzimuthError"]!.GetValue<double>(),
                    AltitudeError = response["AltitudeError"]!.GetValue<double>(),
                    TotalError    = response["TotalError"]!.GetValue<double>(),
                    // TODO: verify exact JSON field names from a live NINA TPAA session.
                    // Log the raw WebSocket message to confirm the direction field names
                    // and the exact strings used (e.g. "LEFT"/"RIGHT" vs "West"/"East").
                    AzDirection  = ParseAzDirection(response["AzimuthCorrectionDirection"]?.GetValue<string>()),
                    AltDirection = ParseAltDirection(response["AltitudeCorrectionDirection"]?.GetValue<string>()),
                };
            }

            if (response["Status"] is not null)
            {
                ProgressReceived?.Invoke(new TpaaProgressEvent
                {
                    Status   = response["Status"]!.GetValue<string>(),
                    Progress = response["Progress"]?.GetValue<double>() ?? 0
                });
            }
        }
    }

    // ── Direction word normalisation ──────────────────────────────────────────

    /// <summary>
    /// Normalises NINA's AZ direction word to the "L"/"R" tokens used by MOVE AZ L/R.
    /// TODO: verify field names and string values against a live NINA TPAA session.
    /// </summary>
    private static string ParseAzDirection(string? word) =>
        word?.ToUpperInvariant() switch
        {
            "LEFT"  or "L" or "WEST"  => "L",
            "RIGHT" or "R" or "EAST"  => "R",
            _                          => "L"   // safe default; log unexpected values
        };

    /// <summary>
    /// Normalises NINA's ALT direction word to "UP"/"DOWN" tokens for MOVE ALT UP/DOWN.
    /// </summary>
    private static string ParseAltDirection(string? word) =>
        word?.ToUpperInvariant() switch
        {
            "UP"   or "U" => "UP",
            "DOWN" or "D" => "DOWN",
            _              => "UP"  // safe default
        };

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!IsConnected) return;
        await SendAsync(JsonSerializer.Serialize(new TpaaStopRequest()), ct);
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
