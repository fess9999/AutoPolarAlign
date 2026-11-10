using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using AutoPolarAlign.NinaPlugin.Settings;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Persistence regression tests, covering two related failures seen on the imaging PC:
///
/// 1. "Learned coefficients silently wiped at NINA startup" (2026-08-31).
///    PluginSettings.Set&lt;T&gt; calls Save() on every property assignment — including the
///    assignments System.Text.Json makes while Load() is deserializing — so each nested
///    Save() committed a half-built object over the good file.
/// 2. "Every Save() denied for a whole night" (2026-08-31, 22:04:59 onward,
///    UnauthorizedAccessException on the atomic rename). Because calibration lived inside
///    settings.json, the night's learned samples went down with it. They now live in their
///    own calibration.json, written independently — the tests below pin that separation.
///
/// TestDataDir points both files at a temp folder; each test still backs up and restores
/// them, so tests don't see each other's state.
/// </summary>
// Both test classes share those same files, so they must not run in parallel.
[Collection("SettingsFile")]
public class PluginSettingsPersistenceTests
{
    private static string SettingsPath    => PluginSettings.SettingsPath;
    private static string CalibrationPath => CalibrationStore.FilePath;

    // Verbatim shape of a real pre-split settings.json — scalars all differ from class
    // defaults, so every one of them triggers Set<T> → Save() during deserialization.
    private const string LegacySettingsJson = """
    {
      "ComPort": "COM15",
      "AdvancedApiUrl": "ws://localhost:1888/v2/tppa",
      "MaxIterations": 10,
      "ProbeSteps": 15000,
      "FloorArcmin": 0.4166666666666667,
      "CeilingArcmin": 1.5,
      "MaxCorrectionsPerIteration": 5,
      "AggressivenessPercent": 70,
      "DamperPercent": 70,
      "ExposureSeconds": 1,
      "Gain": 100,
      "Binning": 1,
      "TpaaAzimuthDeg": 35,
      "TpaaAltitudeDeg": 45,
      "TpaaTimeoutSeconds": 120,
      "TpaaFilterName": "L",
      "MaxSteps": 100000,
      "CoeffSamplesAz": [690.73, 674.70, 743.09, 847.16, 1229.04, 538.13, 457.58],
      "CoeffSamplesAlt": [634.49, 2003.65, 563.38, 1756.95, 1251.40],
      "BacklashStepSamplesAlt": [945.0]
    }
    """;

    /// <summary>Run <paramref name="body"/> with both state files set up as given, restoring whatever was there before.</summary>
    private static void WithStateFiles(string? settingsJson, string? calibrationJson, Action body)
    {
        var paths  = new[] { SettingsPath, CalibrationPath, SettingsPath + ".tmp", CalibrationPath + ".tmp" };
        var backup = new Dictionary<string, string?>();
        foreach (var p in paths) backup[p] = File.Exists(p) ? File.ReadAllText(p) : null;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            foreach (var p in paths) if (File.Exists(p)) File.Delete(p);
            if (settingsJson    is not null) File.WriteAllText(SettingsPath, settingsJson);
            if (calibrationJson is not null) File.WriteAllText(CalibrationPath, calibrationJson);
            body();
        }
        finally
        {
            foreach (var p in paths)
            {
                // A failed-commit test can leave a directory where a file belongs.
                if (Directory.Exists(p)) Directory.Delete(p, recursive: true);
                if (backup[p] is not null) File.WriteAllText(p, backup[p]!);
                else if (File.Exists(p)) File.Delete(p);
            }
        }
    }

    private static PluginSettings SettingsFromDisk() =>
        JsonSerializer.Deserialize<PluginSettings>(File.ReadAllText(SettingsPath))!;

    private static CalibrationStore CalibrationFromDisk() =>
        JsonSerializer.Deserialize<CalibrationStore>(File.ReadAllText(CalibrationPath))!;

    // ══════════════════════════════════════════════════════════════════════════
    // Migration out of settings.json
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void Load_MigratesLegacyCalibrationIntoItsOwnFile()
    {
        WithStateFiles(LegacySettingsJson, calibrationJson: null, () =>
        {
            var loaded = PluginSettings.Load();

            Assert.Equal(7, loaded.Calibration.CoeffSamplesAz.Count);
            Assert.Equal(5, loaded.Calibration.CoeffSamplesAlt.Count);
            Assert.Single(loaded.Calibration.BacklashStepSamplesAlt);

            // Committed to calibration.json…
            var onDisk = CalibrationFromDisk();
            Assert.Equal(7, onDisk.CoeffSamplesAz.Count);
            Assert.Equal(5, onDisk.CoeffSamplesAlt.Count);
            Assert.Single(onDisk.BacklashStepSamplesAlt);

            // …and gone from settings.json, which keeps its scalars. (The original bug:
            // the file was rewritten with empty arrays during deserialization.)
            var settingsText = File.ReadAllText(SettingsPath);
            Assert.DoesNotContain("CoeffSamplesAz", settingsText);
            Assert.DoesNotContain("BacklashStepSamplesAlt", settingsText);
            Assert.Equal("COM15", SettingsFromDisk().ComPort);
        });
    }

    [Fact]
    public void Load_MigratesFloorAndCeilingToAlg2Levels()
    {
        // The same real pre-alg2 file: Floor 0.41667' (25") and Ceiling 1.5' (90") become the
        // first two levels, and a 15' level is appended. Migrating to those two alone (N=2)
        // would ask one TPPA session to drive an arbitrarily large error all the way down to
        // Floor on in-cycle reads — more aggressive than anything the old code did. See docs/alg2.md.
        WithStateFiles(LegacySettingsJson, calibrationJson: null, () =>
        {
            var loaded = PluginSettings.Load();

            Assert.Equal(new[] { 25, 90, 900 }, loaded.LevelsArcsec);
            Assert.Equal(25 / 60.0, loaded.FloorArcmin, 6);

            // The old keys are gone from the file, and Damper with them.
            var settingsText = File.ReadAllText(SettingsPath);
            Assert.DoesNotContain("FloorArcmin",   settingsText);
            Assert.DoesNotContain("CeilingArcmin", settingsText);
            Assert.DoesNotContain("DamperPercent", settingsText);
            Assert.Contains("LevelsArcsec", settingsText);

            // Unrelated scalars survive the migration.
            Assert.Equal(70, SettingsFromDisk().AggressivenessPercent);
        });
    }

    [Fact]
    public void Load_KeepsExistingLevels_AndDoesNotResurrectFloorAndCeiling()
    {
        // A file that already has levels must not be re-migrated by stale Floor/Ceiling keys
        // left in it — otherwise an edited level array would silently revert.
        const string withLevels = """
        {
          "ComPort": "COM15",
          "LevelsArcsec": [30, 120, 1200],
          "FloorArcmin": 0.4166666666666667,
          "CeilingArcmin": 1.5,
          "AggressivenessPercent": 70
        }
        """;

        WithStateFiles(withLevels, calibrationJson: null, () =>
        {
            var loaded = PluginSettings.Load();

            Assert.Equal(new[] { 30, 120, 1200 }, loaded.LevelsArcsec);
            Assert.DoesNotContain("FloorArcmin", File.ReadAllText(SettingsPath));
        });
    }

    [Fact]
    public void Load_PrefersCalibrationFile_AndDropsStaleLegacyKeys()
    {
        // calibration.json already exists (post-migration), but an old settings.json is
        // still carrying its pre-split copy. The dedicated file wins and the stale copy
        // is discarded rather than resurrected.
        WithStateFiles(LegacySettingsJson, """{"CoeffSamplesAz":[111.0,222.0],"CoeffSamplesAlt":[333.0],"BacklashStepSamplesAlt":[]}""", () =>
        {
            var loaded = PluginSettings.Load();

            Assert.Equal(new[] { 111.0, 222.0 }, loaded.Calibration.CoeffSamplesAz);
            Assert.Equal(new[] { 333.0 },        loaded.Calibration.CoeffSamplesAlt);
            Assert.Empty(loaded.Calibration.BacklashStepSamplesAlt);
            Assert.DoesNotContain("CoeffSamplesAz", File.ReadAllText(SettingsPath));
        });
    }

    [Fact]
    public void Load_KeepsLegacyKeys_WhenCalibrationFileCannotBeWritten()
    {
        // Reproduces 2026-08-31's failure mode: the commit is denied. (A directory in the
        // file's place makes File.Move throw the same UnauthorizedAccessException the real
        // machine threw all night.) The legacy arrays must survive so the migration can be
        // retried on the next load instead of being dropped into thin air.
        WithStateFiles(LegacySettingsJson, calibrationJson: null, () =>
        {
            Directory.CreateDirectory(CalibrationPath);

            var loaded = PluginSettings.Load();

            Assert.Equal(7, loaded.Calibration.CoeffSamplesAz.Count);   // correct in memory this run
            Assert.Contains("CoeffSamplesAz", File.ReadAllText(SettingsPath));
        });
    }

    // ══════════════════════════════════════════════════════════════════════════
    // The two files are independent
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void SettingsSave_LeavesCalibrationFileUntouched()
    {
        WithStateFiles(LegacySettingsJson, """{"CoeffSamplesAz":[111.0],"CoeffSamplesAlt":[],"BacklashStepSamplesAlt":[]}""", () =>
        {
            var before = File.ReadAllText(CalibrationPath);

            var s = PluginSettings.Load();
            s.ComPort = "COM99";        // Set<T> → Save()
            s.Save();

            Assert.Equal(before, File.ReadAllText(CalibrationPath));
            Assert.Equal("COM99", SettingsFromDisk().ComPort);
        });
    }

    [Fact]
    public void CalibrationSave_LeavesSettingsFileUntouched()
    {
        WithStateFiles(LegacySettingsJson, """{"CoeffSamplesAz":[111.0],"CoeffSamplesAlt":[],"BacklashStepSamplesAlt":[]}""", () =>
        {
            var s = PluginSettings.Load();
            var before = File.ReadAllText(SettingsPath);

            s.Calibration.CoeffSamplesAz.Add(1234.5);
            Assert.True(s.Calibration.Save());

            Assert.Equal(before, File.ReadAllText(SettingsPath));
            Assert.Equal(2, CalibrationFromDisk().CoeffSamplesAz.Count);
        });
    }

    // ══════════════════════════════════════════════════════════════════════════
    // Anti-clobber guard
    // ══════════════════════════════════════════════════════════════════════════

    [Fact]
    public void CalibrationSave_RefusesToClobberPopulatedBuffersWithEmptyOnes()
    {
        WithStateFiles(null, """{"CoeffSamplesAz":[690.73,674.70],"CoeffSamplesAlt":[634.49],"BacklashStepSamplesAlt":[945.0]}""", () =>
        {
            Assert.False(new CalibrationStore().Save());

            var onDisk = CalibrationFromDisk();
            Assert.Equal(2, onDisk.CoeffSamplesAz.Count);
            Assert.Single(onDisk.CoeffSamplesAlt);
            Assert.Single(onDisk.BacklashStepSamplesAlt);
        });
    }

    [Fact]
    public void CalibrationSave_AllowClear_IsHonouredForExplicitReset()
    {
        WithStateFiles(null, """{"CoeffSamplesAz":[690.73,674.70],"CoeffSamplesAlt":[634.49],"BacklashStepSamplesAlt":[945.0]}""", () =>
        {
            Assert.True(new CalibrationStore().Save(allowClear: true));

            var onDisk = CalibrationFromDisk();
            Assert.Empty(onDisk.CoeffSamplesAz);
            Assert.Empty(onDisk.CoeffSamplesAlt);
            Assert.Empty(onDisk.BacklashStepSamplesAlt);
        });
    }

    [Fact]
    public void CalibrationSave_PersistsSamplesNormally()
    {
        WithStateFiles(null, """{"CoeffSamplesAz":[690.73],"CoeffSamplesAlt":[],"BacklashStepSamplesAlt":[]}""", () =>
        {
            var cal = CalibrationStore.Load();
            cal.CoeffSamplesAz.Add(1234.5);
            cal.BacklashStepSamplesAlt.Add(1719.0);
            Assert.True(cal.Save());

            var onDisk = CalibrationFromDisk();
            Assert.Equal(2, onDisk.CoeffSamplesAz.Count);
            Assert.Single(onDisk.BacklashStepSamplesAlt);
        });
    }

    [Fact]
    public void CalibrationLoad_RecoversFromLeftoverTmp()
    {
        // The state actually found on the imaging PC on 2026-08-31: the committed file frozen
        // mid-run, the newer truth stuck in .tmp because the rename kept being denied.
        WithStateFiles(null, """{"CoeffSamplesAz":[690.73],"CoeffSamplesAlt":[],"BacklashStepSamplesAlt":[]}""", () =>
        {
            var tmp = CalibrationPath + ".tmp";
            File.WriteAllText(tmp, """{"CoeffSamplesAz":[690.73,674.70,743.09],"CoeffSamplesAlt":[634.49],"BacklashStepSamplesAlt":[]}""");
            File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddMinutes(5));

            var cal = CalibrationStore.Load();

            Assert.Equal(3, cal.CoeffSamplesAz.Count);
            Assert.Single(cal.CoeffSamplesAlt);
        });
    }
}
