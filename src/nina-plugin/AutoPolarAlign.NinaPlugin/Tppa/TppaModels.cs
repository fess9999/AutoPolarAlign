using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Tppa;

public sealed class TppaStartRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "start-alignment";

    /// <summary>
    /// Manual mode: the plugin handles corrections itself.
    /// Prevents TPPA from commanding the mount directly.
    /// </summary>
    [JsonPropertyName("ManualMode")]
    public bool ManualMode { get; } = true;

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
}

public sealed class TppaStopRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "stop-alignment";
}

public sealed class TppaResult
{
    public double AzimuthError  { get; init; }   // arcminutes, magnitude
    public double AltitudeError { get; init; }   // arcminutes, magnitude
    public double TotalError    { get; init; }   // arcminutes, magnitude

    /// <summary>"L" or "R" — maps directly to MOVE AZ L/R firmware command.</summary>
    public string AzDirection   { get; init; } = "L";

    /// <summary>"UP" or "DOWN" — maps directly to MOVE ALT UP/DOWN firmware command.</summary>
    public string AltDirection  { get; init; } = "UP";
}

public sealed class TppaProgressEvent
{
    public string Status   { get; init; } = "";
    public double Progress { get; init; }   // 0.0–1.0
}
