using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace AutoPolarAlign.Tests;

/// <summary>
/// Points the plugin's data folder (settings.json, calibration.json, Presets\, logs\) at a
/// fresh temp folder before any test touches it, so running the suite never overwrites the
/// real %LocalAppData%\NINA\AutoPolarAlign files. Must match ApaFiles.DataDirVariable.
/// </summary>
internal static class TestDataDir
{
    public static string Path { get; private set; } = "";

    [ModuleInitializer]
    internal static void Init()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "AutoPolarAlign.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
        Environment.SetEnvironmentVariable("AUTOPOLARALIGN_DATA_DIR", Path);
    }
}
