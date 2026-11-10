using AstroCore.Persistence;

namespace AutoPolarAlign.NinaPlugin.Settings;

/// <summary>
/// The plugin's data folder, %LocalAppData%\NINA\AutoPolarAlign — settings.json,
/// calibration.json, Presets\ and logs\. The atomic-write and .tmp-recovery mechanics
/// are AstroCore's <see cref="JsonFile"/>.
/// <para>
/// Setting the <see cref="DataDirVariable"/> environment variable roots all of it at that
/// folder instead. The test suite does this so it never overwrites the real files.
/// </para>
/// </summary>
internal static class ApaFiles
{
    public const string DataDirVariable = "AUTOPOLARALIGN_DATA_DIR";

    public static readonly JsonFile Store =
        Environment.GetEnvironmentVariable(DataDirVariable) is { Length: > 0 } dir
            ? JsonFile.AtDirectory(dir)
            : new JsonFile("AutoPolarAlign");
}
