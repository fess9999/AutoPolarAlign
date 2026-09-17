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

    // ── Rule 11, as a sizing hint ─────────────────────────────────────────────

    [Fact]
    public void DescribeBands_ReportsCorrectionsPerBand()
    {
        // 40→90 is 2.25x → 2 corrections at 50%; 90→900 is 10x → 4.
        var hint = PluginSettings.DescribeBands(new[] { 40, 90, 900 }, 50, 5);

        Assert.NotNull(hint);
        Assert.Matches(@"40""→90"" \(2\.\dx\) ≈2", hint);
        Assert.Contains("90\"→900\" (10.0x) ≈4", hint);
        Assert.DoesNotContain("not a stall", hint);   // nothing here exceeds the cap
    }

    [Fact]
    public void DescribeBands_OverTheCap_SaysItIsNotAStall()
    {
        // The same levels at the OLD effective rate (Aggressiveness 50 × Damper 70 = 35%): the
        // 10x band needs 6 corrections against a cap of 5. That is NOT a failure — the iteration
        // ends at the cap and the next one carries on from the improved error, so the band simply
        // takes two iterations to cross. The hint says so rather than crying wolf.
        var hint = PluginSettings.DescribeBands(new[] { 40, 90, 900 }, 35, 5);

        Assert.NotNull(hint);
        Assert.Contains("≈6", hint);
        Assert.Contains("not a stall", hint);
    }

    [Fact]
    public void DescribeBands_OnlyBoundedBands_AreDescribed()
    {
        // The top band is open-ended, so there is nothing to size: two levels, one band.
        var hint = PluginSettings.DescribeBands(new[] { 40, 60 }, 50, 5);

        Assert.NotNull(hint);
        Assert.Contains("40\"→60\"", hint);
        Assert.Equal(2, hint!.Split('→').Length);   // one arrow = one band described
    }

    [Fact]
    public void DescribeBands_SingleLevel_HasNoBandToDescribe()
    {
        Assert.Null(PluginSettings.DescribeBands(new[] { 40 }, 10, 1));
    }
}
