using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Media;
using AstroCore.Serial;
using AutoPolarAlign.NinaPlugin.Hardware;
using AutoPolarAlign.NinaPlugin.Settings;
using NINA.Plugin.Interfaces;
using NINA.Plugin.ManifestDefinition;
using NINA.Profile.Interfaces;

namespace AutoPolarAlign.NinaPlugin;

[Export(typeof(IPluginManifest))]
public class Plugin : IPluginManifest
{
    private readonly IProfileService _profileService;

    [ImportingConstructor]
    public Plugin(IProfileService profileService)
    {
        _profileService = profileService;
    }

    public string Name           => "AutoPolarAlign";

    // Bound by the "AutoPolarAlign_Options" DataTemplate (Options.xaml) — NINA sets that
    // template's DataContext to this manifest instance, so the Options page binds through
    // these to the same shared settings/presets the Operate dockable panel uses.
    public PluginSettings    Settings => PluginSettings.Instance;
    public PresetsController Presets  => PresetsController.Instance;

    /// <summary>The controller link, for the Options page's Controller section.</summary>
    public SerialConnection  Connection => ApaConnection.Instance.Connection;

    /// <summary>
    /// Filter names from the active profile's filter wheel configuration.
    /// "Current" is always first — means keep the active filter.
    /// </summary>
    public IEnumerable<string> FilterNames
    {
        get
        {
            yield return "Current";
            var filters = _profileService.ActiveProfile?.FilterWheelSettings?.FilterWheelFilters;
            if (filters is null) yield break;
            foreach (var f in filters)
                yield return f.Name;
        }
    }

    public string Identifier     => "com.fess9999.AutoPolarAlign";
    public string Author         => "fess9999";
    public string Homepage       => "https://github.com/fess9999/AutoPolarAlign";
    public string Repository     => "https://github.com/fess9999/AutoPolarAlign";
    public string ChangelogURL   => "https://github.com/fess9999/AutoPolarAlign/releases";
    public string License        => "MIT";
    public string LicenseURL     => "https://github.com/fess9999/AutoPolarAlign/blob/main/LICENSE";

    public IPluginVersion Version => new PluginVersion { Major = 1, Minor = 0, Patch = 0, Build = 0 };
    public IPluginVersion MinimumApplicationVersion => new PluginVersion { Major = 3, Minor = 0, Patch = 0, Build = 0 };

    public string[] Tags         => new[] { "polar alignment", "automation" };
    public IPluginInstallerDetails Installer    => null!;

    public IPluginDescription Descriptions => new PluginDescription
    {
        // Embedded in this DLL (Resources\logo.png), so it shows offline and needs no web host.
        FeaturedImageURL = "pack://application:,,,/AutoPolarAlign.NinaPlugin;component/Resources/logo.png",
        ShortDescription = "Closed-loop motorized polar alignment using TPPA plate-solving.",
        LongDescription =
            "AutoPolarAlign drives a motorized polar-alignment rig — twin azimuth lead-screw motors " +
            "plus an altitude motor on a Arduino-based controller — through a fully automated, " +
            "closed-loop alignment routine.\n\n" +
            "Working alongside the Three Point Polar Alignment plugin and the Advanced API, it " +
            "repeatedly plate-solves, measures azimuth and altitude error, and applies corrective " +
            "moves — learning each axis's steps-per-arcminute as it goes — until the mount converges " +
            "within tolerance, all without anyone touching the rig by hand.\n\n" +
            "Use the Operate dockable to connect, run, and monitor an alignment session, and the " +
            "options below to tune connection, imaging, alignment-loop and simulation behaviour, " +
            "and to save and load named presets of these settings.",
    };

    // Resource key referenced by ExportMetadata("Icon") on the sequence item.
    public const string IconKey = "AutoPolarAlignIconGeometry";

    // Polar-scope reticle with Polaris, the same design as Resources\logo.png (20×20 grid, EvenOdd,
    // so no two parts may overlap except where a hole is meant):
    //   ring        = the reticle circle, broken where the Polaris circle sits on it
    //   4 ticks     = crosshair, inside the ring; centre dot = the pole
    //   small ring  = the Polaris circle, at about 1 o'clock
    //   4-point star = Polaris
    public const string IconPathData =
        "M 15.89,8.03 A 7.5,7.5 0 1,1 10.73,3.7 L 10.38,5.16 A 6,6 0 1,0 14.51,8.63 Z " +
        "M 11.2,10.45 L 14.95,10.45 L 14.95,11.55 L 11.2,11.55 Z " +
        "M 8.45,13.2 L 8.45,16.95 L 9.55,16.95 L 9.55,13.2 Z " +
        "M 6.8,10.45 L 3.05,10.45 L 3.05,11.55 L 6.8,11.55 Z " +
        "M 8.45,8.8 L 8.45,5.05 L 9.55,5.05 L 9.55,8.8 Z " +
        "M 8.1,11 A 0.9,0.9 0 1,1 9.9,11 A 0.9,0.9 0 1,1 8.1,11 Z " +
        "M 11.11,4.91 A 3,3 0 1,1 17.11,4.91 A 3,3 0 1,1 11.11,4.91 Z " +
        "M 12.06,4.91 A 2.05,2.05 0 1,1 16.16,4.91 A 2.05,2.05 0 1,1 12.06,4.91 Z " +
        "M 14.11,3.36 L 14.41,4.61 L 15.66,4.91 L 14.41,5.21 L 14.11,6.46 L 13.81,5.21 L 12.56,4.91 L 13.81,4.61 Z";

    /// <summary>
    /// Runs at NINA start, whether or not the dock panel is ever opened — so this is where the
    /// controller link starts (and, with AutoConnect on, connects).
    /// </summary>
    public Task Initialize()
    {
        ApaConnection.Instance.Start();
        return Task.CompletedTask;
    }

    public Task Teardown()
    {
        ApaConnection.Instance.Connection.Dispose();
        return Task.CompletedTask;
    }
}
