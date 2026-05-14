using System.Text.Json.Serialization;

namespace AutoPolarAlign.NinaPlugin.Tpaa;

public sealed class TpaaStartRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "start-alignment";

    [JsonPropertyName("ExposureTime")]
    public double ExposureTime { get; init; }

    [JsonPropertyName("Gain")]
    public int Gain { get; init; }

    [JsonPropertyName("Binning")]
    public int Binning { get; init; }
}

public sealed class TpaaStopRequest
{
    [JsonPropertyName("Action")]
    public string Action { get; } = "stop-alignment";
}

public sealed class TpaaResult
{
    public double AzimuthError  { get; init; }   // arcminutes
    public double AltitudeError { get; init; }   // arcminutes
    public double TotalError    { get; init; }   // arcminutes
}

public sealed class TpaaProgressEvent
{
    public string Status   { get; init; } = "";
    public double Progress { get; init; }   // 0.0–1.0
}
