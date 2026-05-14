using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Media;
using AutoPolarAlign.NinaPlugin.Dockable;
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

    public const string IconKey      = "AutoPolarAlignIconGeometry";
    public const string IconPathData =
        "M 10,1.5 A 8.5,8.5 0 0,1 18.5,10 A 8.5,8.5 0 0,1 10,18.5 " +
        "A 8.5,8.5 0 0,1 1.5,10 A 8.5,8.5 0 0,1 10,1.5 Z " +
        "M 10,3.5 A 6.5,6.5 0 0,0 3.5,10 A 6.5,6.5 0 0,0 10,16.5 " +
        "A 6.5,6.5 0 0,0 16.5,10 A 6.5,6.5 0 0,0 10,3.5 Z " +
        "M 10,4.5 L 13,9.5 L 7,9.5 Z " +
        "M 8.5,9.5 L 11.5,9.5 L 11.5,15.5 L 8.5,15.5 Z";

    public Task Initialize()
    {
        // NINA may call Initialize() from a background thread. All WPF resource
        // and DependencyObject operations must run on the UI thread to avoid
        // deadlocking with WPF's internal resource-dictionary lock.
        return Application.Current.Dispatcher.InvokeAsync(() =>
        {
            var geom = PathGeometry.CreateFromGeometry(Geometry.Parse(IconPathData));
            geom.FillRule = FillRule.EvenOdd;
            geom.Freeze();
            Application.Current.Resources[IconKey] = geom;

            // Dockable panel — NINA looks up by key "{fullNamespace}.{ClassName}_Dockable"
            var dockableTemplate = new DataTemplate(typeof(AutoPolarAlignVM))
            {
                VisualTree = new FrameworkElementFactory(typeof(AutoPolarAlignView))
            };
            Application.Current.Resources["AutoPolarAlign.NinaPlugin.Dockable.AutoPolarAlignVM_Dockable"] = dockableTemplate;

            // Sequence item
            var seqTemplate = new DataTemplate(typeof(AutoPolarAlignSequenceItem))
            {
                VisualTree = new FrameworkElementFactory(typeof(AutoPolarAlignSequenceItemView))
            };
            Application.Current.Resources[typeof(AutoPolarAlignSequenceItem)] = seqTemplate;
        }).Task;
    }

    public Task Teardown() => Task.CompletedTask;
}
