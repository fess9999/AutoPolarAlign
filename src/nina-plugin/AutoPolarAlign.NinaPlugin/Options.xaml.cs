using System.ComponentModel.Composition;
using System.Windows;

namespace AutoPolarAlign.NinaPlugin;

// MEF export tells NINA to merge this resource dictionary into the application resources;
// NINA then locates the "AutoPolarAlign_Options" DataTemplate by naming convention
// (matches Plugin.Name) and hosts it on the Options > Plugins > AutoPolarAlign page,
// with its DataContext set to the Plugin (IPluginManifest) instance.
[Export(typeof(ResourceDictionary))]
public partial class Options : ResourceDictionary
{
    public Options()
    {
        InitializeComponent();
    }
}
