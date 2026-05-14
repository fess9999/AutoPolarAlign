using System.Collections.Specialized;
using System.Windows.Controls;

namespace AutoPolarAlign.NinaPlugin.Dockable;

public partial class AutoPolarAlignView : UserControl
{
    public AutoPolarAlignView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => WireAutoScroll();
    }

    private void WireAutoScroll()
    {
        if (DataContext is not AutoPolarAlignVM vm) return;
        vm.Log.CollectionChanged += (_, e) =>
        {
            if (e.Action != NotifyCollectionChangedAction.Add) return;
            ScrollToBottom(OperateLog);
            ScrollToBottom(SetupLog);
        };
    }

    private static void ScrollToBottom(ListBox lb)
    {
        if (lb.Items.Count > 0)
            lb.ScrollIntoView(lb.Items[^1]);
    }
}
