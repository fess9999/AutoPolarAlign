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

    // Polar-scope reticle path (20×20 grid, EvenOdd):
    //   outer ring  = polar scope circular frame
    //   north arrow = align to celestial north pole
    public const string IconPathData =
        "M 10,1.5 A 8.5,8.5 0 0,1 18.5,10 A 8.5,8.5 0 0,1 10,18.5 " +
        "A 8.5,8.5 0 0,1 1.5,10 A 8.5,8.5 0 0,1 10,1.5 Z " +
        "M 10,3.5 A 6.5,6.5 0 0,0 3.5,10 A 6.5,6.5 0 0,0 10,16.5 " +
        "A 6.5,6.5 0 0,0 16.5,10 A 6.5,6.5 0 0,0 10,3.5 Z " +
        "M 10,4.5 L 13,9.5 L 7,9.5 Z " +
        "M 8.5,9.5 L 11.5,9.5 L 11.5,15.5 L 8.5,15.5 Z";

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
