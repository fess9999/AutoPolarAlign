using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AutoPolarAlign.NinaPlugin.Dockable;

public partial class AutoPolarAlignView : UserControl
{
    private AutoPolarAlignVM? _wiredVm;

    public AutoPolarAlignView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => WireAutoScroll();
    }

    private void WireAutoScroll()
    {
        if (DataContext is not AutoPolarAlignVM vm) return;
        if (ReferenceEquals(_wiredVm, vm)) return;   // already subscribed to this VM instance
        _wiredVm = vm;

        vm.Log.CollectionChanged += OnLogChanged;
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;

        // BeginInvoke with Background priority: scroll AFTER the current layout pass completes,
        // preventing re-entrant CollectionChanged → layout → CollectionChanged crashes.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            ScrollToBottom(OperateLog);
            ScrollToBottom(SetupLog);
        });
    }

    private static void ScrollToBottom(ListBox lb)
    {
        if (lb.Items.Count > 0)
            lb.ScrollIntoView(lb.Items[^1]);
    }
}
