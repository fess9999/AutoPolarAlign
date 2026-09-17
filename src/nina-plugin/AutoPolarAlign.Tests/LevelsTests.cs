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
    [InlineData("40; 90;900")]
    [InlineData("  40\t90   900  ")]
    [InlineData("40 90 15m")]
    public void ParseLevels_AcceptsCommonSeparators(string text)
    {
        Assert.Equal(new[] { 40, 90, 900 }, PluginSettings.ParseLevels(text));
    }

    // ── Units ─────────────────────────────────────────────────────────────────

    [Fact]
    public void ParseLevels_ReadsTheUnitOnEachToken()
    {
        // The example from the spec: 40", 1.5' (bare decimal = arcminutes), 90', 2°.
        Assert.Equal(new[] { 40, 90, 5400, 7200 }, PluginSettings.ParseLevels("40 1.5 90m 2d"));
    }

    [Theory]
    [InlineData("40s", 40)]
    [InlineData("40\"", 40)]
    [InlineData("40", 40)]        // bare integer = arcseconds
    [InlineData("1.5m", 90)]
    [InlineData("1.5'", 90)]
    [InlineData("1.5", 90)]       // bare decimal = arcminutes
    [InlineData("1,5", 90)]       // comma is a decimal point, not a separator
    [InlineData("2d", 7200)]
    [InlineData("2°", 7200)]
    [InlineData("0.5d", 1800)]
    [InlineData("90S", 90)]       // case-insensitive
    [InlineData("2.0", 120)]      // written as a decimal → arcminutes, even though the value is whole
    [InlineData("2", 2)]          // …while the same value written plainly is arcseconds
    public void ParseLevels_UnitSuffixes(string token, int expectedArcsec)
    {
        Assert.Equal(new[] { expectedArcsec }, PluginSettings.ParseLevels(token));
    }

    [Fact]
    public void ParseLevels_RoundsToWholeArcseconds()
    {
        // 1.234' = 74.04" → 74". Sub-arcsecond levels are far below what TPPA can resolve.
        Assert.Equal(new[] { 74 }, PluginSettings.ParseLevels("1.234m"));
    }

    [Theory]
    [InlineData(40, "40")]
    [InlineData(90, "90")]
    [InlineData(900, "15m")]
    [InlineData(5400, "90m")]
    [InlineData(7200, "2d")]
    [InlineData(60, "1m")]
    public void FormatLevel_UsesTheLargestWholeUnit(int arcsec, string expected)
    {
        Assert.Equal(expected, PluginSettings.FormatLevel(arcsec));
    }

    [Theory]
    [InlineData("40 1.5 90m 2d")]
    [InlineData("40 90 15m 1d")]
    [InlineData("2° 30s 45,5")]
    public void LevelsText_RoundTripsWhateverUnitsWereTyped(string typed)
    {
        var s = new PluginSettings { LevelsText = typed };
        var once = s.LevelsArcsec.ToArray();

        s.LevelsText = s.LevelsText;   // feed the rendered form straight back in

        Assert.Equal(once, s.LevelsArcsec);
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

        Assert.Equal("40 90 15m", s.LevelsText);      // rendered in the largest whole unit
        Assert.Equal(new[] { 40, 90, 900 }, s.LevelsArcsec);
        Assert.Null(s.LevelsError);
        Assert.Equal(40 / 60.0, s.FloorArcmin, 6);
        Assert.Equal(new[] { 40 / 60.0, 90 / 60.0, 900 / 60.0 }, s.LevelsArcmin);
    }

    // ── Too few levels is rejected, not repaired ──────────────────────────────

    [Fact]
    public void ParseLevels_ReportsWhatItCouldNotRead()
    {
        var levels = PluginSettings.ParseLevels("40 oops 90 0.4s -5 900", out var rejected);

        Assert.Equal(new[] { 40, 90, 900 }, levels);
        // "0.4s" rounds to 0" and "-5" is negative — typos, not levels.
        Assert.Equal(new[] { "oops", "0.4s", "-5" }, rejected);
    }

    [Theory]
    [InlineData("40 90 oops 900", "oops")]
    [InlineData("40 90 15x", "15x")]
    [InlineData("40 90 900 1,,5", "1,,5")]
    public void LevelsText_UnreadableToken_IsRejectedWholeWithAMessage(string text, string bad)
    {
        // Refused whole, even though "40 90" alone would have been a usable list: applying the
        // readable half would leave a configuration the user never typed.
        var s = new PluginSettings { LevelsText = "40 90 900" };

        s.LevelsText = text;

        Assert.Equal(new[] { 40, 90, 900 }, s.LevelsArcsec);
        Assert.Equal("40 90 15m", s.LevelsText);
        Assert.NotNull(s.LevelsError);
        Assert.Contains("Could not read", s.LevelsError);
        Assert.Contains(bad, s.LevelsError);
    }

    [Theory]
    [InlineData("20")]          // the case that prompted this: one level
    [InlineData("")]            // cleared field
    public void LevelsText_FewerThanTwoLevels_IsRejectedAndTheLiveValueKept(string text)
    {
        // With a single level every axis is in the top band, so there is no level BELOW its
        // target: rule 8 can never fire and one implausible correction would be accepted as
        // converged. Refuse the edit, keep what is in force, and say why. (A typo takes the
        // "could not read" path instead — see LevelsText_UnreadableToken_*.)
        var s = new PluginSettings { LevelsText = "40 90 900" };

        s.LevelsText = text;

        Assert.Equal(new[] { 40, 90, 900 }, s.LevelsArcsec);
        Assert.Equal("40 90 15m", s.LevelsText);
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
        Assert.Matches(@"40→90 \(2\.\dx\) ≈2", hint);
        Assert.Contains("90→15m (10.0x) ≈4", hint);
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
        Assert.Contains("40→1m", hint);
        Assert.Equal(2, hint!.Split('→').Length);   // one arrow = one band described
    }

    [Fact]
    public void DescribeBands_SingleLevel_HasNoBandToDescribe()
    {
        Assert.Null(PluginSettings.DescribeBands(new[] { 40 }, 10, 1));
    }
}
