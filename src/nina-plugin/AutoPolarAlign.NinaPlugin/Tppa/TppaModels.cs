using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Tppa;

// ── Outgoing requests ─────────────────────────────────────────────────────────

public sealed class TppaStartRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "start-alignment";

    [JsonPropertyName("ManualMode")]
    public bool ManualMode { get; } = false;

    [JsonPropertyName("ExposureTime")]
    public double ExposureTime { get; init; }

    [JsonPropertyName("Gain")]
    public int Gain { get; init; }

    [JsonPropertyName("Binning")]
    public int Binning { get; init; }

    [JsonPropertyName("AzDegrees")]
    public int AzDegrees { get; init; }

    [JsonPropertyName("AzMinutes")]
    public int AzMinutes { get; init; } = 0;

    [JsonPropertyName("AzSeconds")]
    public double AzSeconds { get; init; } = 0;

    [JsonPropertyName("AltDegrees")]
    public int AltDegrees { get; init; }

    [JsonPropertyName("AltMinutes")]
    public int AltMinutes { get; init; } = 0;

    [JsonPropertyName("AltSeconds")]
    public double AltSeconds { get; init; } = 0;

    /// <summary>
    /// Filter name to switch to before imaging. Null means "use current filter" (field omitted from JSON).
    /// The wire key must be "Filter": ninaAPI's TPPARequest and TPPA's DockablePolarAlignmentVM both read
    /// that name, and ninaAPI silently drops any key it does not know.
    /// </summary>
    [JsonPropertyName("Filter")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FilterName { get; init; }
}

public sealed class TppaStopRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "stop-alignment";
}

// ── Client status ─────────────────────────────────────────────────────────────

public enum TppaStatus
{
    /// <summary>TPPA has not been started, or was stopped / disconnected.</summary>
    Stopped,

    /// <summary>TPPA is imaging or slewing — progress response with Progress &lt; 1.0.</summary>
    InProgress,

    /// <summary>
    /// TPPA has completed its imaging sequence and is emitting alignment results
    /// (one per exposure). Progress response with Progress ≥ 1.0.
    /// </summary>
    Measuring,

    /// <summary>User clicked Pause in the TPPA UI.</summary>
    Paused,
}

// ── Incoming WebSocket responses ──────────────────────────────────────────────
//
// Outer envelope: { "Response": <payload> }
// The payload shape varies; see derived types below.

/// <summary>
/// Outer envelope fields present on every ninaAPI WebSocket response.
/// Derived types carry the parsed <c>Response</c> payload.
/// </summary>
public abstract class TppaWsResponse
{
    /// <summary>HTTP-style status code — 200 = success, anything else = error/retry.</summary>
    public int    StatusCode { get; init; } = 200;

    /// <summary>
    /// Local wall-clock time the message came off the WebSocket (set by the pump before parsing).
    /// Same clock as NINA's own log, so it lines up with NINA's millisecond "Starting Exposure" /
    /// "Calculated Error" entries. Defaults to construction time.
    /// </summary>
    public DateTime ReceivedAt { get; init; } = DateTime.Now;
    public bool   Success    { get; init; } = true;
    public string Error      { get; init; } = "";
}

/// <summary>
/// Alignment measurement — sent once per plate-solve cycle.
/// AzimuthError and AltitudeError are signed: positive = L / DOWN, negative = R / UP.
/// Values are in arcminutes (TppaWsClient converts from the raw degree values the API returns).
/// </summary>
public sealed class TppaAlignmentResponse : TppaWsResponse
{
    [JsonPropertyName("AzimuthError")]
    public double AzimuthError  { get; init; }

    [JsonPropertyName("AltitudeError")]
    public double AltitudeError { get; init; }

    [JsonPropertyName("TotalError")]
    public double TotalError    { get; init; }
}

/// <summary>
/// Progress update — sent while TPPA is imaging or slewing between points.
/// </summary>
public sealed class TppaProgressResponse : TppaWsResponse
{
    [JsonPropertyName("Status")]
    public string Status   { get; init; } = "";

    [JsonPropertyName("Progress")]
    public double Progress { get; init; }   // 0.0–1.0
}

/// <summary>
/// Simple acknowledgement — Response is a plain string scalar
/// (e.g. "started procedure", "stopped") rather than a JSON object.
/// </summary>
public sealed class TppaAcknowledgeResponse : TppaWsResponse
{
    public string Message { get; init; } = "";
}

// ── Internal domain model ─────────────────────────────────────────────────────
//
// Converted from TppaAlignmentResponse by the client.
// AlignmentLoop works exclusively with this type.

public sealed class TppaResult
{
    public double AzimuthError  { get; init; }   // arcminutes, magnitude (≥ 0)
    public double AltitudeError { get; init; }   // arcminutes, magnitude (≥ 0)
    public double TotalError    { get; init; }   // arcminutes, magnitude

    /// <summary>"L" or "R" — maps directly to MOVE AZ L/R firmware command.</summary>
    public string AzDirection   { get; init; } = "L";

    /// <summary>"UP" or "DOWN" — maps directly to MOVE ALT UP/DOWN firmware command.</summary>
    public string AltDirection  { get; init; } = "UP";

    /// <summary>When the underlying TPPA message was received — see <see cref="TppaWsResponse.ReceivedAt"/>.</summary>
    public DateTime ReceivedAt  { get; init; }

    /// <summary>
    /// Converts a signed <see cref="TppaAlignmentResponse"/> (positive = L / DOWN)
    /// into the magnitude + direction form used by the alignment algorithm.
    /// </summary>
    public static TppaResult From(TppaAlignmentResponse r) => new()
    {
        AzimuthError  = Math.Abs(r.AzimuthError),
        AltitudeError = Math.Abs(r.AltitudeError),
        TotalError    = r.TotalError,
        AzDirection   = r.AzimuthError  >= 0 ? "L" : "R",
        AltDirection  = r.AltitudeError >= 0 ? "DOWN" : "UP",
        ReceivedAt    = r.ReceivedAt,
    };
}
