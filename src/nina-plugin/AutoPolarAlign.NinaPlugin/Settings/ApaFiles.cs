using AstroCore.Persistence;

namespace AutoPolarAlign.NinaPlugin.Settings;

/// <summary>
/// The plugin's data folder, %LocalAppData%\NINA\AutoPolarAlign — settings.json,
/// calibration.json, Presets\ and logs\. The atomic-write and .tmp-recovery mechanics
/// are AstroCore's <see cref="JsonFile"/>.
/// </summary>
internal static class ApaFiles
{
    public static readonly JsonFile Store = new("AutoPolarAlign");
}
