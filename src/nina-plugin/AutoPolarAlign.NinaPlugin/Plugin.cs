using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Media;
using AutoPolarAlign.NinaPlugin.Sequencer;
using NINA.Plugin.Interfaces;
using NINA.Plugin.ManifestDefinition;

namespace AutoPolarAlign.NinaPlugin;

[Export(typeof(IPluginManifest))]
public class Plugin : IPluginManifest
{
    public string Name           => "AutoPolarAlign";
    public string Identifier     => "com.fess9999.AutoPolarAlign";
    public string Author         => "fess9999";
    public string Homepage       => "";
    public string Repository     => "https://github.com/fess9999/AutoPolarAlign";
    public string ChangelogURL   => "";
    public string License        => "MIT";
    public string LicenseURL     => "";

    public IPluginVersion Version => new PluginVersion { Major = 1, Minor = 0, Patch = 0, Build = 0 };
    public IPluginVersion MinimumApplicationVersion => new PluginVersion { Major = 3, Minor = 0, Patch = 0, Build = 0 };

    public string[] Tags         => new[] { "polar alignment", "automation" };
    public IPluginInstallerDetails Installer    => null!;
    public IPluginDescription      Descriptions => null!;

    // Resource key used in ExportMetadata("Icon", ...) on the sequence item.
    public const string IconKey = "AutoPolarAlignIconGeometry";

    public Task Initialize()
    {
        // Polar-scope reticle icon (20×20 grid, EvenOdd fill):
        //   • Outer ring  = polar scope circular frame
        //   • North arrow = align to north / celestial pole
        //
        // EvenOdd rule creates the ring from two concentric circles,
        // then the arrow (triangle + rectangle) renders inside the inner hole.
        const string pathData =
            // Ring: outer circle (r=8.5)
            "M 10,1.5 A 8.5,8.5 0 0,1 18.5,10 A 8.5,8.5 0 0,1 10,18.5 " +
            "A 8.5,8.5 0 0,1 1.5,10 A 8.5,8.5 0 0,1 10,1.5 Z " +
            // Ring: inner circle (r=6.5) — toggles the fill, producing a ring
            "M 10,3.5 A 6.5,6.5 0 0,0 3.5,10 A 6.5,6.5 0 0,0 10,16.5 " +
            "A 6.5,6.5 0 0,0 16.5,10 A 6.5,6.5 0 0,0 10,3.5 Z " +
            // North arrow: triangle head (apex at top, base at y=9.5)
            "M 10,4.5 L 13,9.5 L 7,9.5 Z " +
            // North arrow: rectangle body (downward stem)
            "M 8.5,9.5 L 11.5,9.5 L 11.5,15.5 L 8.5,15.5 Z";

        var geom = PathGeometry.CreateFromGeometry(Geometry.Parse(pathData));
        geom.FillRule = FillRule.EvenOdd;
        geom.Freeze();
        Application.Current.Resources[IconKey] = geom;

        // DataTemplate linking AutoPolarAlignSequenceItem → its inline editor view.
        var template = new DataTemplate(typeof(AutoPolarAlignSequenceItem))
        {
            VisualTree = new FrameworkElementFactory(typeof(AutoPolarAlignSequenceItemView))
        };
        Application.Current.Resources[typeof(AutoPolarAlignSequenceItem)] = template;

        return Task.CompletedTask;
    }

    public Task Teardown() => Task.CompletedTask;
}
