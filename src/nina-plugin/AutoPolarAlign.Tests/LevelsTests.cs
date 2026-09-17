using AutoPolarAlign.NinaPlugin.Settings;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// The alg2 level array: how the editor's text becomes a usable list, and the rule-11 check
/// that a band is actually crossable at the configured aggressiveness and correction cap.
/// All static — nothing here touches the real settings files.
/// </summary>
[Collection("SettingsFile")]   // LevelsText_RoundTrips constructs PluginSettings, whose setters Save()
public class LevelsTests
{
    // ── Parsing / normalising ─────────────────────────────────────────────────

    [Fact]
    public void ParseLevels_SortsDeduplicatesAndDropsNonPositive()
    {
        Assert.Equal(new[] { 40, 90, 900 }, PluginSettings.ParseLevels("900 40 90 40 0 -5"));
    }

    [Theory]
    [InlineData("40,90,900")]
    [InlineData("40; 90;900")]
    [InlineData("  40\t90   900  ")]
    public void ParseLevels_AcceptsCommonSeparators(string text)
    {
        Assert.Equal(new[] { 40, 90, 900 }, PluginSettings.ParseLevels(text));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nonsense")]
    [InlineData("0 -1")]
    [InlineData(null)]
    public void ParseLevels_UnusableInput_FallsBackToDefaults(string? text)
    {
        // The loop indexes levels[0] unconditionally, so an empty array must never reach it.
        Assert.Equal(PluginSettings.DefaultLevelsArcsec, PluginSettings.ParseLevels(text));
    }

    [Fact]
    public void NormaliseLevels_CapsTheCount()
    {
        var many = Enumerable.Range(1, PluginSettings.MaxLevels + 4).Select(i => i * 10);
        Assert.Equal(PluginSettings.MaxLevels, PluginSettings.NormaliseLevels(many).Count);
    }

    [Fact]
    public void LevelsText_RoundTripsThroughTheEditorForm()
    {
        var s = new PluginSettings { LevelsText = "900 40 90" };

        Assert.Equal("40 90 900", s.LevelsText);
        Assert.Equal(new[] { 40, 90, 900 }, s.LevelsArcsec);
        Assert.Equal(40 / 60.0, s.FloorArcmin, 6);
        Assert.Equal(new[] { 40 / 60.0, 90 / 60.0, 900 / 60.0 }, s.LevelsArcmin);
    }

    // ── Rule 11: is every bounded band actually crossable? ────────────────────

    [Fact]
    public void ValidateLevels_SilentWhenEveryBandIsReachable()
    {
        // 40→90 is 2.25x (2 corrections at 50%), 90→900 is 10x (4) — both within a cap of 5.
        Assert.Null(PluginSettings.ValidateLevels(new[] { 40, 90, 900 }, 50, 5));
    }

    [Fact]
    public void ValidateLevels_WarnsWhenABandNeedsMoreCorrectionsThanTheCap()
    {
        // The same levels at the OLD effective rate (Aggressiveness 50 × Damper 70 = 35%):
        // the 10x band needs ceil(log 10 / log(1/0.65)) = 6 corrections, more than the cap of 5.
        // An axis would burn the cap every iteration and the run would die at MaxIterations.
        var warning = PluginSettings.ValidateLevels(new[] { 40, 90, 900 }, 35, 5);

        Assert.NotNull(warning);
        Assert.Contains("90\"→900\"", warning);
        Assert.Contains("MaxCorrectionsPerIteration", warning);
    }

    [Fact]
    public void ValidateLevels_IgnoresTheUnboundedTopBand()
    {
        // Only consecutive pairs are checked. Starting far above the top level is fine — it
        // just costs extra iterations, which is the intended behaviour, not a misconfiguration.
        Assert.Null(PluginSettings.ValidateLevels(new[] { 40, 60 }, 50, 5));
    }

    [Fact]
    public void ValidateLevels_SingleLevel_HasNoBandToCheck()
    {
        Assert.Null(PluginSettings.ValidateLevels(new[] { 40 }, 10, 1));
    }
}
