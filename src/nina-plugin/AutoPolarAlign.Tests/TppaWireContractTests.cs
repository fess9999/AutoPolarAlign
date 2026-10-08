using System.Text.Json;
using System.Text.Json.Nodes;
using AutoPolarAlign.NinaPlugin.Tppa;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// The start request must use the keys ninaAPI's <c>TPPARequest</c> knows: ninaAPI deserialises into
/// that class and silently drops anything else before TPPA sees it. Until 2026-10-07 the filter went
/// out as "FilterName", so TPPA never switched filter.
/// </summary>
public class TppaWireContractTests
{
    // ninaAPI 2.2.15.2, WebService/V2/TPPASocket.cs — TPPARequest's properties. TPPA 2.2.7.0's
    // DockablePolarAlignmentVM reads the same names off the forwarded object.
    private static readonly HashSet<string> NinaApiKeys = new()
    {
        "Action", "ManualMode", "TargetDistance", "MoveRate", "EastDirection", "StartFromCurrentPosition",
        "AltDegrees", "AltMinutes", "AltSeconds", "AzDegrees", "AzMinutes", "AzSeconds",
        "AlignmentTolerance", "Filter", "ExposureTime", "Binning", "Gain", "Offset", "SearchRadius",
    };

    private static JsonObject Serialize(TppaStartRequest r) =>
        JsonNode.Parse(JsonSerializer.Serialize(r))!.AsObject();

    [Fact]
    public void StartRequest_UsesOnlyKeysNinaApiKnows()
    {
        var json = Serialize(new TppaStartRequest { ExposureTime = 1, Gain = 100, Binning = 1, FilterName = "L" });

        var unknown = json.Select(kv => kv.Key).Where(k => !NinaApiKeys.Contains(k)).ToList();
        Assert.Empty(unknown);
    }

    [Fact]
    public void StartRequest_SendsFilterUnderFilterKey()
    {
        var json = Serialize(new TppaStartRequest { FilterName = "L" });

        Assert.Equal("L", json["Filter"]?.GetValue<string>());
    }

    [Fact]
    public void StartRequest_CurrentFilter_OmitsTheKey()
    {
        var json = Serialize(new TppaStartRequest { FilterName = null });

        Assert.False(json.ContainsKey("Filter"));
    }
}
