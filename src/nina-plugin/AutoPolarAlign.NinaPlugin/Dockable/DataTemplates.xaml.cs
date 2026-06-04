using System.ComponentModel.Composition;
using System.Windows;
using System.Windows.Media;

namespace AutoPolarAlign.NinaPlugin.Dockable;

// MEF export tells NINA to merge this resource dictionary into the application resources.
[Export(typeof(ResourceDictionary))]
public partial class DataTemplates : ResourceDictionary
{
    public DataTemplates()
    {
        InitializeComponent();

        // Register the icon geometry here — inside the ResourceDictionary that NINA merges —
        // so it is available before any sequence-item rendering, avoiding the timing race
        // that occurs when registering via Plugin.Initialize() → Application.Current.Resources.
        var pg = PathGeometry.CreateFromGeometry(Geometry.Parse(Plugin.IconPathData));
        pg.FillRule = FillRule.EvenOdd;
        pg.Freeze();
        var gg = new GeometryGroup();
        gg.Children.Add(pg);
        gg.Freeze();
        this[Plugin.IconKey] = gg;
    }
}
