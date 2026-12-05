using System.Windows.Controls;

namespace CanDataAnalyse.App.Controls;

internal static class ListScrolling
{
    internal static void EnableRecycling(ItemsControl control)
    {
        // Keep the items panel in charge of scrolling so pixel offsets do not disable virtualization.
        ScrollViewer.SetCanContentScroll(control, true);
        VirtualizingPanel.SetIsVirtualizing(control, true);
        VirtualizingPanel.SetVirtualizationMode(control, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(control, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLengthUnit(control, VirtualizationCacheLengthUnit.Page);
        VirtualizingPanel.SetCacheLength(control, new VirtualizationCacheLength(0.5));
    }
}
