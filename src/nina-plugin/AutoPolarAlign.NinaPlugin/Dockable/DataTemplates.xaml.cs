using System.ComponentModel.Composition;
using System.Windows;

namespace AutoPolarAlign.NinaPlugin.Dockable;

// MEF export tells NINA to merge this resource dictionary into the application resources.
[Export(typeof(ResourceDictionary))]
public partial class DataTemplates : ResourceDictionary
{
    public DataTemplates()
    {
        InitializeComponent();
    }
}
