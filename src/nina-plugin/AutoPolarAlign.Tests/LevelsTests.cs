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
    public void ParseLevels_UnusableInput_YieldsNothing(string? text)
    {
        // Parsing does not invent levels — a typo must not quietly become a working
        // configuration. The setter decides what to do with a too-short result.
        Assert.Empty(PluginSettings.ParseLevels(text));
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
        Assert.Null(s.LevelsError);
        Assert.Equal(40 / 60.0, s.FloorArcmin, 6);
        Assert.Equal(new[] { 40 / 60.0, 90 / 60.0, 900 / 60.0 }, s.LevelsArcmin);
    }

    // ── Too few levels is rejected, not repaired ──────────────────────────────

    [Theory]
    [InlineData("20")]          // the case that prompted this: one level
    [InlineData("")]            // cleared field
    [InlineData("oops")]        // typo
    public void LevelsText_FewerThanTwoLevels_IsRejectedAndTheLiveValueKept(string text)
    {
        // With a single level every axis is in the top band, so there is no level BELOW its
        // target: rule 8 can never fire and one implausible correction would be accepted as
        // converged. Refuse the edit, keep what is in force, and say why.
        var s = new PluginSettings { LevelsText = "40 90 900" };

        s.LevelsText = text;

        Assert.Equal(new[] { 40, 90, 900 }, s.LevelsArcsec);
        Assert.Equal("40 90 900", s.LevelsText);
        Assert.NotNull(s.LevelsError);
        Assert.Contains("at least 2 levels", s.LevelsError);
    }

    [Fact]
    public void LevelsText_ValidEditAfterARejectedOne_ClearsTheError()
    {
        var s = new PluginSettings { LevelsText = "40 90 900" };
        s.LevelsText = "20";
        Assert.NotNull(s.LevelsError);

        s.LevelsText = "30 120";

        Assert.Null(s.LevelsError);
        Assert.Equal(new[] { 30, 120 }, s.LevelsArcsec);
    }

    [Fact]
    public void LevelsArcsec_TooShortOnDisk_FallsBackToDefaults()
    {
        // A hand-edited settings.json with one level must not reach the loop, which indexes
        // levels[0] and assumes a band structure exists.
        var s = new PluginSettings();
        typeof(PluginSettings)
            .GetField("_levelsArcsec", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
            .SetValue(s, new List<int> { 20 });

        Assert.Equal(PluginSettings.DefaultLevelsArcsec, s.LevelsArcsec);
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
