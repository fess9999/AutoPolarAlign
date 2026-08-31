using System;
using System.IO;
using System.Text.Json;
using AutoPolarAlign.NinaPlugin.Settings;
using Xunit;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Regression tests for the "learned coefficients silently wiped at NINA startup" bug
/// (found 2026-08-31 on IMAGINGPC). PluginSettings.Set&lt;T&gt; calls Save() on every
/// property assignment — including the assignments System.Text.Json makes while Load()
/// is deserializing. The three calibration buffers are declared (and so assigned) last,
/// so each nested Save() wrote the half-built object — correct scalars, empty buffers —
/// straight over the good file.
///
/// These tests drive the real settings path, so each one backs it up and restores it.
/// </summary>
// Both test classes drive the real %LocalAppData% settings.json (PluginSettings has a
// hard-coded path), so they must not run in parallel with each other.
[Collection("SettingsFile")]
public class PluginSettingsPersistenceTests
{
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NINA", "AutoPolarAlign", "settings.json");

    // Verbatim shape of a real settings.json — scalars all differ from class defaults,
    // so every one of them triggers Set<T> → Save() during deserialization.
    private const string PopulatedJson = """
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

    private static void WithSettingsFile(string contents, Action body)
    {
        var backup = File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, contents);
            body();
        }
        finally
        {
            if (backup is not null) File.WriteAllText(SettingsPath, backup);
            else if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
        }
    }

    private static PluginSettings ReadFromDisk() =>
        JsonSerializer.Deserialize<PluginSettings>(File.ReadAllText(SettingsPath))!;

    [Fact]
    public void Load_LeavesCalibrationBuffersIntactOnDisk()
    {
        WithSettingsFile(PopulatedJson, () =>
        {
            var loaded = PluginSettings.Load();

            Assert.Equal(7, loaded.CoeffSamplesAz.Count);
            Assert.Equal(5, loaded.CoeffSamplesAlt.Count);
            Assert.Single(loaded.BacklashStepSamplesAlt);

            // The bug: the file was rewritten with empty arrays during deserialization.
            var onDisk = ReadFromDisk();
            Assert.Equal(7, onDisk.CoeffSamplesAz.Count);
            Assert.Equal(5, onDisk.CoeffSamplesAlt.Count);
            Assert.Single(onDisk.BacklashStepSamplesAlt);
            Assert.Equal("COM15", onDisk.ComPort);   // scalars still round-trip
        });
    }

    [Fact]
    public void Save_RefusesToClobberPopulatedCalibrationWithEmptyBuffers()
    {
        WithSettingsFile(PopulatedJson, () =>
        {
            var blank = new PluginSettings { ComPort = "COM99" };
            blank.Save();

            var onDisk = ReadFromDisk();
            Assert.Equal(7, onDisk.CoeffSamplesAz.Count);
            Assert.Equal(5, onDisk.CoeffSamplesAlt.Count);
            Assert.Single(onDisk.BacklashStepSamplesAlt);
        });
    }

    [Fact]
    public void Save_AllowClearCalibration_IsHonouredForExplicitReset()
    {
        WithSettingsFile(PopulatedJson, () =>
        {
            var blank = new PluginSettings();
            blank.Save(allowClearCalibration: true);

            var onDisk = ReadFromDisk();
            Assert.Empty(onDisk.CoeffSamplesAz);
            Assert.Empty(onDisk.CoeffSamplesAlt);
            Assert.Empty(onDisk.BacklashStepSamplesAlt);
        });
    }

    [Fact]
    public void Save_PersistsCalibrationNormally()
    {
        WithSettingsFile(PopulatedJson, () =>
        {
            var s = PluginSettings.Load();
            s.CoeffSamplesAz.Add(1234.5);
            s.Save();

            Assert.Equal(8, ReadFromDisk().CoeffSamplesAz.Count);
        });
    }
}
